using System.Diagnostics;
using System.Runtime.InteropServices;
using static IntelligentCursor.Native;

namespace IntelligentCursor;

/// Écoute le clavier et la souris de tout le système (crochets bas niveau) pour le raccourci choisi.
///  • maintenu                    → push-to-talk (début / fin / annulation)
///  • appui bref / double appui   → barre de chat
///  • commandes configurables     → Réglages › Commandes
/// Une combinaison avec touche est interceptée (elle n'atteint pas l'app au premier plan) ;
/// un raccourci « modificateurs seuls » laisse passer les événements et s'efface si Ctrl+C, Ctrl-clic… sont utilisés.
///
/// Les crochets tournent sur leur propre thread, jamais sur celui de l'interface : Windows attend leur réponse
/// avant de livrer chaque frappe. Si l'interface se bloque, le clavier du reste du système n'est jamais retenu.
/// Les callbacks sont renvoyés sur le thread de l'interface.
internal sealed class HotkeyMonitor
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

    /// Une touche vue pendant l'enregistrement d'un raccourci (Réglages › Commandes).
    /// `Held` : modificateurs enfoncés (avec leur côté) après l'événement ; `AltGr` : le faux Ctrl gauche d'AltGr vient d'être retiré.
    public readonly record struct RecordedKey(int Vk, bool Down, bool Repeat, int[] Held, bool AltGr);

    /// Pendant l'enregistrement, toutes les touches sont lues ici (vrais codes, côté gauche/droit, AltGr, touche Copilot)
    /// et retenues : Win n'ouvre pas Démarrer, Alt n'active pas de menu, la touche Copilot ne lance pas Copilot.
    public static Action<RecordedKey>? Recorder;
    private static volatile bool hookActive;
    public static bool HookActive => hookActive;

    private Thread? thread;
    private uint threadId;
    private nint keyboardHook, mouseHook;
    private HookProc? keyboardProc, mouseProc;   // gardés en vie (sinon le GC les libère)
    private readonly System.Windows.Threading.Dispatcher ui = System.Windows.Application.Current.Dispatcher;
    public bool IsRunning => keyboardHook != 0;

    // État du raccourci (protégé par `gate`).
    private readonly HashSet<int> modsDown = new();
    private readonly Dictionary<int, uint> keysDown = new();
    private readonly HashSet<int> swallowed = new();
    private bool down, polluted, holding;
    private long downAt, lastTapAt;
    private int holdGeneration;
    private Timer? holdTimer;
    private uint lastLCtrlTime;
    private int pendingMask;

    private const long HoldDelay = 300, TapMax = 300, DoubleTapWindow = 420;
    private static long Now => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    public bool Start()
    {
        if (thread != null) return IsRunning;
        var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            keyboardProc = KeyboardCallback;
            mouseProc = MouseCallback;
            var mod = GetModuleHandle(null);
            var kb = SetWindowsHookEx(WH_KEYBOARD_LL, keyboardProc, mod, 0);
            if (kb == 0) Log.Error($"Crochet clavier refusé (erreur {Marshal.GetLastWin32Error()})");
            var ms = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, mod, 0);
            keyboardHook = kb;
            mouseHook = ms;
            hookActive = kb != 0;
            ready.Set();
            while (GetMessage(out var msg, 0, 0, 0) > 0) { }
            if (kb != 0) UnhookWindowsHookEx(kb);
            if (ms != 0) UnhookWindowsHookEx(ms);
            if (keyboardHook == kb) hookActive = false;
            if (keyboardHook == kb) keyboardHook = 0;
            if (mouseHook == ms) mouseHook = 0;
        })
        {
            IsBackground = true,
            Name = "Intelligent Cursor — clavier",
            Priority = ThreadPriority.Highest,
        };
        thread.Start();
        ready.Wait(3000);
        if (IsRunning) Log.Info("Crochets clavier et souris actifs (thread dédié)");
        return IsRunning;
    }

    public void Stop()
    {
        if (threadId != 0) PostThreadMessage(threadId, WM_QUIT, 0, 0);
        thread?.Join(1000);
        thread = null;
        threadId = 0;
    }

    private void Post(Action a) => ui.BeginInvoke(a);

    // MARK: Clavier

    private nint KeyboardCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            bool swallow = false;
            int mask = 0;
            try
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                int msg = (int)wParam;
                bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                lock (gate)
                {
                    pendingMask = 0;
                    swallow = HandleKey(k, isDown);
                    mask = pendingMask;
                }
            }
            catch (Exception e) { Log.Error("Crochet clavier", e); }
            // Masque Alt/Win (voir Vk.Mask) ; -1 : seulement le masque, sinon le masque puis le relâchement de cette touche.
            if (mask != 0)
            {
                try { InputController.MaskModifier(mask == -1 ? null : mask); }
                catch (Exception e) { Log.Error("Masque Alt/Win", e); }
            }
            if (swallow) return 1;
        }
        return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
    }

    /// Renvoie true pour avaler l'événement. Toujours appelé sous `gate`.
    private bool HandleKey(KBDLLHOOKSTRUCT k, bool isDown)
    {
        // Événements envoyés par l'app (agent, copie, collage) : jamais interprétés comme venant de l'utilisateur.
        if (k.dwExtraInfo == InputController.Marker) return false;
        int vk = (int)k.vkCode;

        // Enregistrement seulement si une de nos fenêtres est au premier plan (sinon le clavier ne doit jamais être retenu).
        bool recording = IsRecordingShortcut && Recorder != null && OursInFront();

        // AltGr (claviers français) envoie un faux Ctrl gauche : on l'ignore.
        if (vk == Vk.LCtrl && isDown) lastLCtrlTime = k.time;
        if (vk == Vk.LCtrl && (k.scanCode & 0x200) != 0) return recording;
        bool altGr = false;
        if (vk == Vk.RAlt && isDown && modsDown.Contains(Vk.LCtrl) && k.time == lastLCtrlTime)
        {
            modsDown.Remove(Vk.LCtrl);
            altGr = true;
        }

        var config = KeyConfig.Shared;
        var trigger = config.Trigger;
        long now = Now;

        if (Vk.IsModifier(vk))
        {
            vk = NormalizeModifier(vk, k);
            // Pendant l'enregistrement les touches sont retenues : Windows les croit relâchées, ne pas élaguer.
            if (!recording) Prune(vk);
            bool wasActive = down && !polluted;
            bool changed = isDown ? modsDown.Add(vk) : modsDown.Remove(vk);
            if (recording)
            {
                if (changed || altGr) Record(new RecordedKey(vk, isDown, false, modsDown.ToArray(), altGr));
                return true;
            }
            if (!changed || IsRecordingShortcut) return false;
            if (trigger.IsModifierOnly) ModifierChanged(trigger, vk, now);
            // Déclencheur Alt ou Win utilisé seul : relâché tel quel, il activerait le menu de l'app ou Démarrer.
            if (!isDown && wasActive && trigger.IsModifierOnly && Vk.ModOf(vk) is Mods.Alt or Mods.Win)
            {
                pendingMask = vk;
                return true;
            }
            return false;
        }

        if (recording)
        {
            bool rep = isDown && keysDown.TryGetValue(vk, out var t) && k.time - t < 700;
            if (isDown) keysDown[vk] = k.time; else keysDown.Remove(vk);
            swallowed.Remove(vk);
            Record(new RecordedKey(vk, isDown, rep, modsDown.ToArray(), false));
            return true;
        }
        if (IsRecordingShortcut) return false;
        Prune(0);
        var flags = CurrentMods();

        if (!isDown)
        {
            keysDown.Remove(vk);
            bool wasSwallowed = swallowed.Remove(vk);
            // Le déclencheur relâché (avant le test « avalé » : sa frappe l'a été aussi).
            if (!trigger.IsModifierOnly && down && vk == trigger.KeyCode)
            {
                Release(now, tapIsSingle: true);
                return true;
            }
            return wasSwallowed;
        }

        // Répétition automatique : la touche est déjà enfoncée (et pas une touche « oubliée » depuis longtemps).
        bool repeat = keysDown.TryGetValue(vk, out var last) && k.time - last < 700;
        keysDown[vk] = k.time;

        // Commandes configurables : seulement celles dont le contexte est actif.
        var active = scopes;
        foreach (var (command, binding) in config.Bindings)
        {
            if (!active.Contains(command.Scope())) continue;
            if (!binding.Matches(vk, flags, modsDown, trigger)) continue;
            if (down) Pollute();
            swallowed.Add(vk);
            if (!repeat)
            {
                var cb = OnCommand;
                Post(() => cb(command));
                MaskIfNeeded();
            }
            return true;
        }

        if (trigger.IsModifierOnly)
        {
            if (down) Pollute();
            return false;
        }
        if (vk != trigger.KeyCode || flags != trigger.Modifiers)
        {
            if (down) Pollute();
            return false;
        }
        swallowed.Add(vk);
        if (repeat || down) return true;
        Press(now);
        MaskIfNeeded();
        return true;
    }

    /// Une touche avalée pendant qu'Alt ou Win est enfoncé : Windows n'a vu que Alt/Win seul, et au relâchement
    /// il activerait le menu de l'app ou ouvrirait Démarrer. Une frappe « masque » l'en empêche.
    private void MaskIfNeeded()
    {
        if (pendingMask != 0) return;
        foreach (var m in modsDown)
            if (Vk.ModOf(m) is Mods.Alt or Mods.Win) { pendingMask = -1; return; }
    }

    private void Record(RecordedKey key)
    {
        var sink = Recorder;
        if (sink != null) Post(() => sink(key));
    }

    private static readonly uint OwnProcess = (uint)Environment.ProcessId;

    private static bool OursInFront()
    {
        var fg = GetForegroundWindow();
        if (fg == 0) return false;
        GetWindowThreadProcessId(fg, out var pid);
        return pid == OwnProcess;
    }

    /// Les crochets donnent parfois VK_SHIFT/VK_CONTROL/VK_MENU génériques : on retrouve le côté.
    private static int NormalizeModifier(int vk, KBDLLHOOKSTRUCT k)
    {
        bool extended = (k.flags & 1) != 0;
        return vk switch
        {
            Vk.Ctrl => extended ? Vk.RCtrl : Vk.LCtrl,
            Vk.Alt => extended ? Vk.RAlt : Vk.LAlt,
            Vk.Shift => k.scanCode == 0x36 ? Vk.RShift : Vk.LShift,
            _ => vk,
        };
    }

    /// Une touche relâchée pendant que Windows ne nous transmettait rien (écran de verrouillage, UAC…)
    /// resterait « enfoncée » pour toujours : on vérifie l'état réel des autres modificateurs.
    private void Prune(int except)
    {
        if (modsDown.Count == 0) return;
        foreach (var m in modsDown.ToArray())
            if (m != except && !IsDown(m)) modsDown.Remove(m);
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
        // Une seule touche modificatrice : on exige ce côté-là précisément, et pas l'autre.
        bool sideOK = true;
        int key = s.ModifierKeyCode ?? 0;
        bool sided = s.IsSingleModifier && Vk.Side(key) != null;
        if (sided) sideOK = modsDown.Contains(key) && !modsDown.Contains(Vk.Twin(key));

        if (!down)
        {
            if (flags != wanted || !sideOK) return;
            if (sided && vk != key) return;
            Press(now);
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

    // MARK: Souris

    private nint MouseCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN)
            {
                try
                {
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (m.dwExtraInfo != InputController.Marker)
                    {
                        lock (gate) { if (down) Pollute(); }
                        var cb = OnMouseDown;
                        int x = m.pt.X, y = m.pt.Y;
                        Post(() => cb(x, y));
                    }
                }
                catch { }
            }
        }
        return CallNextHookEx(mouseHook, nCode, wParam, lParam);
    }
}
