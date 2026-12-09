using System.Diagnostics;

namespace IntelligentCursor;

/// Écoute le clavier et la souris de tout le système pour le raccourci choisi.
///  • maintenu                    → push-to-talk (début / fin / annulation)
///  • appui bref / double appui   → barre de chat
///  • commandes configurables     → Réglages › Raccourcis
///
/// Sources, par ordre de préférence :
///  • evdev (/dev/input/event*) : X11 comme Wayland, mais il faut faire partie du groupe « input » ;
///  • X11 (état du clavier relu toutes les 8 ms) : session X11 seulement.
/// Sous X11, les combinaisons avec touche sont en plus « saisies » (XGrabKey synchrone) : celles qui
/// correspondent à une commande active sont avalées, les autres rendues telles quelles à l'application.
/// Sous Wayland, rien ne peut être avalé : la touche atteint aussi l'application.
/// Les callbacks sont renvoyés sur le thread de l'interface.
internal sealed unsafe class HotkeyMonitor
{
    public Action OnHoldStart = () => { };
    public Action OnHoldEnd = () => { };
    public Action OnHoldCancel = () => { };
    public Action OnTap = () => { };
    public Action<Command> OnCommand = _ => { };
    public Action<int, int> OnMouseDown = (_, _) => { };

    private readonly object gate = new();
    private HashSet<CommandScope> scopes = [CommandScope.Global];

    /// Contextes actifs (mis à jour depuis l'interface) : seules leurs commandes sont interceptées.
    public HashSet<CommandScope> Scopes
    {
        get { lock (gate) return new(scopes); }
        set { lock (gate) scopes = value; }
    }

    private static volatile bool isRecording;
    public static bool IsRecordingShortcut { get => isRecording; set => isRecording = value; }

    /// Une touche vue pendant l'enregistrement d'un raccourci (Réglages › Raccourcis).
    public readonly record struct RecordedKey(int Vk, bool Down, bool Repeat, int[] Held, bool AltGr);

    public static Action<RecordedKey>? Recorder;
    private static volatile bool hookActive;
    public static bool HookActive => hookActive;

    /// Une de nos fenêtres a-t-elle le clavier ? (tenu à jour par l'application)
    public static volatile bool OursActive;

    /// Nom de la source active (Diagnostic, Réglages).
    public static string SourceLabel { get; private set; } = "aucune";

    private Thread? thread, grabThread;
    private volatile bool stopping;
    public bool IsRunning => hookActive && thread != null;

    // État du raccourci (protégé par `gate`).
    private readonly HashSet<int> modsDown = new();
    private readonly HashSet<int> keysDown = new();
    private bool down, polluted, holding;
    private long downAt, lastTapAt;
    private int holdGeneration;
    private Timer? holdTimer;

    private const long HoldDelay = 300, TapMax = 300, DoubleTapWindow = 420;
    private static long Now => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    // MARK: Démarrage

    /// Peut-on lire les claviers directement (groupe « input ») ?
    public static bool CanReadDevices => KeyboardDevices().Any(p => Libc.Access(p, Libc.R_OK) == 0);

    private static IEnumerable<string> KeyboardDevices()
    {
        try { return Directory.GetFiles("/dev/input", "event*").OrderBy(p => p.Length).ThenBy(p => p); }
        catch { return []; }
    }

    public bool Start()
    {
        if (thread != null) return IsRunning;
        stopping = false;
        var ready = new ManualResetEventSlim();
        bool ok = false;
        if (CanReadDevices)
        {
            thread = new Thread(() => { ok = EvdevLoop(ready); }) { IsBackground = true, Name = "Intelligent Cursor — clavier (evdev)" };
            SourceLabel = "evdev";
        }
        else if (X11.Available && !Os.IsWayland)
        {
            thread = new Thread(() => { ok = PollLoop(ready); }) { IsBackground = true, Name = "Intelligent Cursor — clavier (X11)" };
            SourceLabel = "X11";
        }
        else if (X11.Available)
        {
            // Wayland sans accès à evdev : X11 ne voit le clavier que lorsqu'une fenêtre X11 a le focus.
            thread = new Thread(() => { ok = PollLoop(ready); }) { IsBackground = true, Name = "Intelligent Cursor — clavier (X11)" };
            SourceLabel = "X11 (limité sous Wayland)";
        }
        else
        {
            Log.Error("Aucune source pour le clavier (ni evdev ni X11)");
            return false;
        }
        thread.Start();
        ready.Wait(3000);
        hookActive = ok || ready.IsSet;
        if (!Os.IsWayland && X11.Available)
        {
            grabThread = new Thread(GrabLoop) { IsBackground = true, Name = "Intelligent Cursor — saisie des touches" };
            grabThread.Start();
        }
        Log.Info($"Écoute du clavier : {SourceLabel}{(grabThread != null ? " + saisie X11" : "")}");
        // Sous Wayland, il faut l'accès à evdev pour que le raccourci marche partout.
        if (Os.IsWayland && SourceLabel != "evdev") hookActive = false;
        return IsRunning;
    }

    public void Stop()
    {
        stopping = true;
        thread?.Join(1000);
        grabThread?.Join(1000);
        thread = grabThread = null;
        hookActive = false;
    }

    private static void Post(Action a) => Avalonia.Threading.Dispatcher.UIThread.Post(a);

    // MARK: Source evdev

    private sealed class Device { public int Fd; public string Path = ""; public bool Keys, Buttons; }

    private bool EvdevLoop(ManualResetEventSlim ready)
    {
        var devices = new List<Device>();
        long lastScan = 0;

        var nameBuf = new byte[256];
        var keyBuf = new byte[96];
        void Scan()
        {
            lastScan = Now;
            foreach (var path in KeyboardDevices())
            {
                if (devices.Any(d => d.Path == path)) continue;
                int fd = Libc.Open(path, Libc.O_RDONLY | Libc.O_NONBLOCK | Libc.O_CLOEXEC);
                if (fd < 0) continue;
                Array.Clear(nameBuf);
                Array.Clear(keyBuf);
                string n;
                fixed (byte* name = nameBuf) { Libc.Ioctl(fd, Libc.EVIOCGNAME(255), name); n = new string((sbyte*)name); }
                fixed (byte* keys = keyBuf) Libc.Ioctl(fd, Libc.EVIOCGBIT(1, 96), keys);   // EV_KEY
                bool Bit(int b) => (keyBuf[b / 8] & (1 << (b % 8))) != 0;
                bool isKeyboard = Bit(30) && Bit(44) && Bit(57);          // A, Z, Espace
                bool isMouse = Bit(0x110);                                // BTN_LEFT
                if (n.StartsWith(InputController.VirtualDevicePrefix) || (!isKeyboard && !isMouse && !Bit(29) && !Bit(97)))
                {
                    Libc.Close(fd);
                    continue;
                }
                devices.Add(new Device { Fd = fd, Path = path, Keys = isKeyboard || Bit(29) || Bit(97), Buttons = isMouse });
                Log.Debug($"evdev : {path} « {n} »{(isKeyboard ? " clavier" : "")}{(isMouse ? " souris" : "")}");
            }
        }

        Scan();
        ready.Set();
        if (devices.Count == 0) { Log.Error("evdev : aucun clavier lisible"); }
        byte* ev = stackalloc byte[24 * 64];
        var fds = new Libc.PollFd[64];
        while (!stopping)
        {
            if (Now - lastScan > 3000) Scan();   // claviers branchés après coup
            int n = Math.Min(devices.Count, fds.Length);
            for (int i = 0; i < n; i++) fds[i] = new Libc.PollFd { Fd = devices[i].Fd, Events = Libc.POLLIN };
            int r;
            fixed (Libc.PollFd* p = fds) r = Libc.Poll(p, (nuint)n, 250);
            if (r <= 0) continue;
            for (int i = n - 1; i >= 0; i--)
            {
                if ((fds[i].Revents & (Libc.POLLERR | Libc.POLLHUP | Libc.POLLNVAL)) != 0)
                {
                    Libc.Close(devices[i].Fd);
                    devices.RemoveAt(i);   // débranché
                    continue;
                }
                if ((fds[i].Revents & Libc.POLLIN) == 0) continue;
                nint got = Libc.Read(devices[i].Fd, ev, 24 * 64);
                for (int off = 0; off + 24 <= got; off += 24)
                {
                    ushort type = *(ushort*)(ev + off + 16), code = *(ushort*)(ev + off + 18);
                    int value = *(int*)(ev + off + 20);
                    if (type != 1) continue;   // EV_KEY
                    try
                    {
                        if (code is >= 0x110 and <= 0x117) { if (value == 1) MouseDown(); }
                        else if (code < 0x100) Key(code, value);
                    }
                    catch (Exception e) { Log.Error("Écoute du clavier", e); }
                }
            }
        }
        foreach (var d in devices) Libc.Close(d.Fd);
        return true;
    }

    // MARK: Source X11 (sondage)

    private bool PollLoop(ManualResetEventSlim ready)
    {
        var d = X11.OpenPrivate();
        if (d == 0) { ready.Set(); return false; }
        var root = X11.XDefaultRootWindow(d);
        byte* prev = stackalloc byte[32], cur = stackalloc byte[32];
        new Span<byte>(prev, 32).Clear();
        X11.XQueryKeymap(d, prev);
        uint prevButtons = 0;
        ready.Set();
        while (!stopping)
        {
            Thread.Sleep(8);
            X11.XQueryKeymap(d, cur);
            bool ours = InputController.Injecting;
            for (int i = 0; i < 32; i++)
            {
                if (cur[i] == prev[i]) continue;
                int changed = cur[i] ^ prev[i];
                for (int b = 0; b < 8; b++)
                {
                    if ((changed & (1 << b)) == 0) continue;
                    int xcode = i * 8 + b;
                    if (xcode < 8 || ours) continue;
                    try { Key(xcode - 8, (cur[i] & (1 << b)) != 0 ? 1 : 0); }
                    catch (Exception e) { Log.Error("Écoute du clavier", e); }
                }
                prev[i] = cur[i];
            }
            if (X11.XQueryPointer(d, root, out _, out _, out _, out _, out _, out _, out uint mask))
            {
                uint buttons = mask & (X11.Button1Mask | X11.Button2Mask | X11.Button3Mask);
                if ((buttons & ~prevButtons) != 0 && !ours) MouseDown();
                prevButtons = buttons;
            }
        }
        X11.XCloseDisplay(d);
        return true;
    }

    // MARK: Traitement

    private void MouseDown()
    {
        lock (gate) { if (down) Pollute(); }
        var p = Native.Cursor;
        var cb = OnMouseDown;
        Post(() => cb(p.X, p.Y));
    }

    /// value : 0 relâchée, 1 enfoncée, 2 répétition automatique.
    private void Key(int evdev, int value)
    {
        int vk = Keymap.VkFromEvdev(evdev);
        if (vk == 0) return;
        bool isDown = value != 0;
        Keymap.SetDown(vk, isDown);
        bool mask;
        lock (gate)
        {
            pendingMask = false;
            HandleKey(vk, isDown, value == 2);
            mask = pendingMask;
        }
        if (mask)
        {
            try { InputController.MaskModifier(null); }
            catch (Exception e) { Log.Error("Masque Alt/Super", e); }
        }
    }

    private bool pendingMask;

    /// Toujours appelé sous `gate`.
    private void HandleKey(int vk, bool isDown, bool autoRepeat)
    {
        bool recording = IsRecordingShortcut && Recorder != null && OursActive;
        var config = KeyConfig.Shared;
        var trigger = config.Trigger;
        long now = Now;

        if (Vk.IsModifier(vk))
        {
            if (autoRepeat) return;
            bool changed = isDown ? modsDown.Add(vk) : modsDown.Remove(vk);
            if (recording)
            {
                if (changed) Record(new RecordedKey(vk, isDown, false, modsDown.ToArray(), vk == Vk.RAlt && Vk.HasAltGr));
                return;
            }
            if (!changed || IsRecordingShortcut) return;
            if (trigger.IsModifierOnly) ModifierChanged(trigger, vk, now);
            return;
        }

        if (recording)
        {
            bool rep = isDown && (autoRepeat || keysDown.Contains(vk));
            if (isDown) keysDown.Add(vk); else keysDown.Remove(vk);
            Record(new RecordedKey(vk, isDown, rep, modsDown.ToArray(), false));
            return;
        }
        if (IsRecordingShortcut) return;
        var flags = CurrentMods();

        if (!isDown)
        {
            keysDown.Remove(vk);
            if (!trigger.IsModifierOnly && down && vk == trigger.KeyCode) Release(now, tapIsSingle: true);
            return;
        }

        bool repeat = autoRepeat || keysDown.Contains(vk);
        keysDown.Add(vk);

        // Commandes configurables : seulement celles dont le contexte est actif.
        var active = scopes;
        foreach (var (command, binding) in config.Bindings)
        {
            if (!active.Contains(command.Scope())) continue;
            if (!binding.Matches(vk, flags, modsDown, trigger)) continue;
            if (down) Pollute();
            if (!repeat)
            {
                var cb = OnCommand;
                Post(() => cb(command));
                MaskIfNeeded();
            }
            return;
        }

        if (trigger.IsModifierOnly || vk != trigger.KeyCode || flags != trigger.Modifiers)
        {
            if (down) Pollute();
            return;
        }
        if (repeat || down) return;
        Press(now);
        MaskIfNeeded();
    }

    /// Alt ou Super tenu pendant une commande : relâché seul, il ouvrirait la vue d'ensemble du bureau
    /// (Super) ou le menu de l'application (Alt). Une frappe « masque » l'en empêche.
    private void MaskIfNeeded()
    {
        foreach (var m in modsDown)
            if (Vk.ModOf(m) is Mods.Alt or Mods.Win) { pendingMask = true; return; }
    }

    private static void Record(RecordedKey key)
    {
        var sink = Recorder;
        sink?.Invoke(key);   // le destinataire repasse lui-même sur le thread de l'interface
    }

    private Mods CurrentMods()
    {
        var m = Mods.None;
        foreach (var vk in modsDown) m |= Vk.ModOf(vk);
        return m;
    }

    private void ModifierChanged(Shortcut s, int vk, long now)
    {
        var flags = CurrentMods();
        var wanted = s.Modifiers;
        bool sideOK = true;
        int key = s.ModifierKeyCode ?? 0;
        bool sided = s.IsSingleModifier && Vk.Side(key) != null;
        if (sided) sideOK = modsDown.Contains(key) && !modsDown.Contains(Vk.Twin(key));

        if (!down)
        {
            if (flags != wanted || !sideOK) return;
            if (sided && vk != key) return;
            Press(now);
            // Déclencheur Alt ou Super seul : la frappe masque est envoyée tout de suite (sous Linux, on ne peut
            // pas retenir son relâchement comme sous Windows).
            if ((wanted & (Mods.Alt | Mods.Win)) != 0) pendingMask = true;
        }
        else if ((flags & wanted) != wanted || (sided && !modsDown.Contains(key)))
        {
            Release(now, tapIsSingle: false);
        }
        else if (flags != wanted || !sideOK)
        {
            Pollute();
        }
    }

    private void Press(long now)
    {
        down = true;
        polluted = false;
        downAt = now;
        int gen = ++holdGeneration;
        holdTimer?.Dispose();
        holdTimer = new Timer(_ =>
        {
            lock (gate)
            {
                if (gen != holdGeneration || !down || polluted) return;
                holding = true;
                lastTapAt = 0;
                Log.Info("maintien détecté → écoute");
                var cb = OnHoldStart;
                Post(() => cb());
            }
        }, null, HoldDelay, Timeout.Infinite);
    }

    private void Pollute()
    {
        polluted = true;
        holdGeneration++;
        lastTapAt = 0;
        if (holding)
        {
            holding = false;
            var cb = OnHoldCancel;
            Post(() => cb());
        }
    }

    private void Release(long now, bool tapIsSingle)
    {
        down = false;
        holdGeneration++;
        if (holding)
        {
            holding = false;
            var cb = OnHoldEnd;
            Post(() => cb());
            return;
        }
        if (polluted || now - downAt >= TapMax) { lastTapAt = 0; return; }
        if (tapIsSingle)
        {
            Log.Info("appui bref → barre");
            var cb = OnTap;
            Post(() => cb());
            return;
        }
        if (lastTapAt > 0 && now - lastTapAt < DoubleTapWindow)
        {
            lastTapAt = 0;
            Log.Info("double appui → barre");
            var cb = OnTap;
            Post(() => cb());
        }
        else lastTapAt = now;
    }

    // MARK: Saisie X11 (pour avaler les combinaisons)

    /// La combinaison doit-elle être retenue (pas transmise à l'application) ? `held` : modificateurs enfoncés (avec leur côté).
    private bool WouldSwallow(int vk, HashSet<int> held)
    {
        if (IsRecordingShortcut) return false;
        var config = KeyConfig.Shared;
        var trigger = config.Trigger;
        var m = Mods.None;
        foreach (var k in held) m |= Vk.ModOf(k);
        HashSet<CommandScope> active;
        lock (gate) active = scopes;
        foreach (var (command, binding) in config.Bindings)
            if (active.Contains(command.Scope()) && binding.Matches(vk, m, held, trigger)) return true;
        return !trigger.IsModifierOnly && vk == trigger.KeyCode && m == trigger.Modifiers;
    }

    private static uint XMask(Mods m) =>
        (m.HasFlag(Mods.Ctrl) ? X11.ControlMask : 0) | (m.HasFlag(Mods.Shift) ? X11.ShiftMask : 0) |
        (m.HasFlag(Mods.Alt) ? X11.Mod1Mask : 0) | (m.HasFlag(Mods.Win) ? X11.Mod4Mask : 0);

    /// Combinaisons à saisir : (code X, masque) pour le déclencheur avec touche et les commandes des contextes actifs.
    private HashSet<(int Code, uint Mask)> WantedGrabs()
    {
        var set = new HashSet<(int, uint)>();
        if (IsRecordingShortcut) return set;
        var config = KeyConfig.Shared;
        var trigger = config.Trigger;
        HashSet<CommandScope> active;
        lock (gate) active = scopes;
        void Add(int vk, Mods mods)
        {
            int code = Keymap.EvdevFromVk(vk);
            if (code > 0) set.Add((code + 8, XMask(mods)));
        }
        if (!trigger.IsModifierOnly && trigger.KeyCode is int t) Add(t, trigger.Modifiers);
        foreach (var (command, binding) in config.Bindings)
        {
            if (!active.Contains(command.Scope()) || !binding.IsUsable(trigger) || binding.KeyCode is not int k) continue;
            Add(k, binding.IsLinked ? trigger.Modifiers : binding.Modifiers);
        }
        return set;
    }

    private void GrabLoop()
    {
        var d = X11.OpenPrivate();
        if (d == 0) return;
        var root = X11.XDefaultRootWindow(d);
        var grabbed = new HashSet<(int Code, uint Mask)>();
        uint[] locks = [0, X11.LockMask, X11.Mod2Mask, X11.LockMask | X11.Mod2Mask];
        byte* ev = stackalloc byte[192];
        byte* keymap = stackalloc byte[32];
        int fd = X11.XConnectionNumber(d);
        long lastCheck = 0;

        void Apply()
        {
            var wanted = WantedGrabs();
            if (wanted.SetEquals(grabbed)) return;
            foreach (var g in grabbed.Except(wanted))
                foreach (var l in locks) X11.XUngrabKey(d, g.Code, g.Mask | l, root);
            foreach (var g in wanted.Except(grabbed))
                foreach (var l in locks) X11.XGrabKey(d, g.Code, g.Mask | l, root, 1, X11.GrabModeAsync, X11.GrabModeSync);
            X11.XSync(d, 0);
            grabbed = wanted;
        }

        while (!stopping)
        {
            if (Now - lastCheck > 150) { lastCheck = Now; try { Apply(); } catch (Exception e) { Log.Error("Saisie X11", e); } }
            if (X11.XPending(d) == 0)
            {
                var pfd = new Libc.PollFd { Fd = fd, Events = Libc.POLLIN };
                Libc.Poll(&pfd, 1, 150);
                continue;
            }
            X11.XNextEvent(d, ev);
            int type = *(int*)ev;
            if (type != X11.KeyPress && type != X11.KeyRelease) continue;
            uint keycode = *(uint*)(ev + 84);
            if (type == X11.KeyRelease)
            {
                X11.XAllowEvents(d, X11.AsyncKeyboard, 0);
                X11.XFlush(d);
                continue;
            }
            bool swallow = false;
            try
            {
                int vk = Keymap.VkFromEvdev((int)keycode - 8);
                // Modificateurs réellement enfoncés, avec leur côté.
                X11.XQueryKeymap(d, keymap);
                var held = new HashSet<int>();
                foreach (var m in new[] { Vk.LCtrl, Vk.RCtrl, Vk.LShift, Vk.RShift, Vk.LAlt, Vk.RAlt, Vk.LWin, Vk.RWin })
                {
                    int c = Keymap.EvdevFromVk(m) + 8;
                    if (c > 8 && (keymap[c / 8] & (1 << (c % 8))) != 0) held.Add(m);
                }
                swallow = vk != 0 && !InputController.Injecting && WouldSwallow(vk, held);
            }
            catch (Exception e) { Log.Error("Saisie X11", e); }
            X11.XAllowEvents(d, swallow ? X11.AsyncKeyboard : X11.ReplayKeyboard, 0);
            X11.XFlush(d);
        }
        foreach (var g in grabbed)
            foreach (var l in locks) X11.XUngrabKey(d, g.Code, g.Mask | l, root);
        X11.XCloseDisplay(d);
    }
}
