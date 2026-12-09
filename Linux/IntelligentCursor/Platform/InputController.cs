using System.Runtime.InteropServices;

namespace IntelligentCursor;

/// Pilote la souris et le clavier. Coordonnées : pixels physiques (celles d'X11).
/// Deux moyens d'envoyer des événements :
///  • XTest (session X11, et applications X11 sous Wayland) : touches, clics, et n'importe quel caractère
///    (on attribue un instant une touche libre au caractère absent du clavier, comme xdotool) ;
///  • un clavier et une souris virtuels (/dev/uinput) : marche partout, Wayland compris, mais demande
///    l'accès au périphérique (Réglages › Autorisations). Les caractères absents du clavier y sont collés.
/// Nos propres événements sont repérés (Injecting) pour que l'écoute des raccourcis les ignore.
internal static partial class InputController
{
    public const nint Marker = 0x1CA6E7;

    public sealed class UnknownKeyException(string key) : Exception($"Unknown key name: {key}");

    // evdev (linux/input-event-codes.h)
    private const int KEY_LEFTCTRL = 29, KEY_LEFTSHIFT = 42, KEY_LEFTALT = 56, KEY_RIGHTALT = 100, KEY_LEFTMETA = 125,
        KEY_ENTER = 28, KEY_TAB = 15, KEY_MASK = 240 /* KEY_UNKNOWN : sans effet */;

    // MARK: Nos propres événements

    private static long busyUntil;
    /// Vrai pendant (et juste après) l'envoi d'événements par l'app.
    public static bool Injecting => Environment.TickCount64 < Interlocked.Read(ref busyUntil);
    private static void MarkBusy() => Interlocked.Exchange(ref busyUntil, Environment.TickCount64 + 120);

    // MARK: Moyen d'envoi

    private enum Backend { None, XTest, Uinput }

    private static Backend? chosen;
    private static Backend Current
    {
        get
        {
            if (chosen is { } b) return b;
            bool xtest = HasXTest();
            // Sous Wayland, XTest n'atteint que les fenêtres X11 : le périphérique virtuel est préféré.
            if (Os.IsWayland && Uinput.Writable) chosen = Backend.Uinput;
            else if (xtest) chosen = Backend.XTest;
            else if (Uinput.Writable) chosen = Backend.Uinput;
            else chosen = Backend.None;
            Log.Info($"Clavier et souris simulés : {Label(chosen.Value)}");
            return chosen.Value;
        }
    }

    /// À rappeler après avoir accordé l'accès à /dev/uinput.
    public static void Reset() => chosen = null;

    public static bool CanInject => Current != Backend.None;
    public static bool UsesVirtualDevice => Current == Backend.Uinput;
    public static string BackendLabel => Label(Current);

    private static string Label(Backend b) => b switch
    {
        Backend.XTest => Os.IsWayland ? "XTest (applications X11 seulement)" : "XTest",
        Backend.Uinput => "périphérique virtuel (uinput)",
        _ => "indisponible",
    };

    private static bool HasXTest() => X11.With(d => { try { return X11.XTestQueryExtension(d, out _, out _, out _, out _) != 0; } catch { return false; } }, false);

    private static void Key(int evdev, bool down)
    {
        if (evdev <= 0) return;
        MarkBusy();
        switch (Current)
        {
            case Backend.XTest: X11.With(d => { X11.XTestFakeKeyEvent(d, (uint)(evdev + 8), down ? 1 : 0, 0); X11.XFlush(d); }); break;
            case Backend.Uinput: Uinput.Key(evdev, down); break;
        }
    }

    private static void Keys(IEnumerable<(int Evdev, bool Down)> seq)
    {
        foreach (var (c, d) in seq) Key(c, d);
    }

    private static int Code(int vk) => vk == Vk.Mask ? KEY_MASK : Keymap.EvdevFromVk(vk);

    /// 1 gauche, 2 milieu, 3 droit.
    private static void MouseButton(int button, bool down)
    {
        MarkBusy();
        switch (Current)
        {
            case Backend.XTest: X11.With(d => { X11.XTestFakeButtonEvent(d, (uint)button, down ? 1 : 0, 0); X11.XFlush(d); }); break;
            case Backend.Uinput: Uinput.Button(button, down); break;
        }
    }

    private static void MoveRaw(int x, int y)
    {
        MarkBusy();
        switch (Current)
        {
            case Backend.XTest: X11.With(d => { X11.XTestFakeMotionEvent(d, -1, x, y, 0); X11.XFlush(d); }); break;
            case Backend.Uinput: Uinput.MoveTo(x, y); break;
        }
        Native.Remember(x, y);
    }

    /// Molette : crans positifs vers le haut / la droite.
    private static void Wheel(bool horizontal, int clicks)
    {
        MarkBusy();
        switch (Current)
        {
            case Backend.XTest:
                uint button = horizontal ? (clicks > 0 ? 7u : 6u) : (clicks > 0 ? 4u : 5u);
                X11.With(d =>
                {
                    for (int i = 0; i < Math.Abs(clicks); i++) { X11.XTestFakeButtonEvent(d, button, 1, 0); X11.XTestFakeButtonEvent(d, button, 0, 0); }
                    X11.XFlush(d);
                });
                break;
            case Backend.Uinput: Uinput.Wheel(horizontal, clicks); break;
        }
    }

    // MARK: Touches brutes

    public static void TapKeyRaw(int vk) { int c = Code(vk); Key(c, true); Key(c, false); }

    /// Frappe « masque » pendant que Alt ou Super est tenu (sinon relâcher Super ouvre la vue d'ensemble
    /// du bureau), puis éventuellement le relâchement de cette touche.
    public static void MaskModifier(int? thenRelease)
    {
        Key(KEY_MASK, true); Key(KEY_MASK, false);
        if (thenRelease is int vk) Key(Code(vk), false);
    }

    public static void KeyDown(int vk) => Key(Code(vk), true);
    public static void KeyUp(int vk) => Key(Code(vk), false);

    // MARK: Souris

    public static (int X, int Y) CursorLocation
    {
        get { var p = Native.Cursor; return (p.X, p.Y); }
    }

    public static async Task Move(int x, int y)
    {
        MoveRaw(x, y);
        await Task.Delay(40);
    }

    public enum Button { Left, Right, Middle }

    private static int Number(Button b) => b switch { Button.Right => 3, Button.Middle => 2, _ => 1 };

    public static async Task Click(Button button, (int X, int Y)? at, int count, Mods mods)
    {
        if (at is { } p) await Move(p.X, p.Y);
        int n = Number(button);
        PressMods(mods, true);
        for (int i = 0; i < Math.Max(count, 1); i++)
        {
            MouseButton(n, true);
            await Task.Delay(20);
            MouseButton(n, false);
            await Task.Delay(50);
        }
        PressMods(mods, false);
    }

    public static void LeftButton(bool down) => MouseButton(1, down);

    public static async Task Drag((int X, int Y) a, (int X, int Y) b, Mods mods)
    {
        await Move(a.X, a.Y);
        PressMods(mods, true);
        MouseButton(1, true);
        await Task.Delay(30);
        const int steps = 16;
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            MoveRaw((int)Math.Round(a.X + (b.X - a.X) * t), (int)Math.Round(a.Y + (b.Y - a.Y) * t));
            await Task.Delay(12);
        }
        MouseButton(1, false);
        PressMods(mods, false);
        await Task.Delay(40);
    }

    public static async Task Scroll((int X, int Y)? at, string direction, int amount, Mods mods)
    {
        if (at is { } p) await Move(p.X, p.Y);
        int n = Math.Max(amount, 1);
        PressMods(mods, true);
        switch (direction)
        {
            case "up": Wheel(false, n); break;
            case "down": Wheel(false, -n); break;
            case "left": Wheel(true, -n); break;
            case "right": Wheel(true, n); break;
        }
        PressMods(mods, false);
        await Task.Delay(60);
    }

    // MARK: Clavier

    /// Tape du texte tel quel, quelle que soit la disposition du clavier.
    public static Task Type(string text, CancellationToken ct = default) => TypeText(text, ct, newline: Mods.None, human: null);

    /// Sur Linux, la frappe passe toujours par les vraies touches : identique à Type.
    public static Task TypeKeystrokes(string text, CancellationToken ct = default) => TypeText(text, ct, newline: Mods.None, human: null);

    /// Frappe « humaine » : caractère par caractère, rythme irrégulier, petites pauses après les espaces
    /// et la ponctuation, et de temps en temps une pause plus longue. Retour à la ligne : Maj+Entrée (n'envoie pas).
    public static Task TypeHuman(string text, double meanDelay, CancellationToken ct = default) => TypeText(text, ct, newline: Mods.Shift, human: meanDelay);

    private static async Task TypeText(string text, CancellationToken ct, Mods newline, double? human)
    {
        var rnd = Random.Shared;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var missing = new System.Text.StringBuilder();   // caractères absents du clavier, collés d'un bloc (uinput)

        async Task FlushMissing()
        {
            if (missing.Length == 0) return;
            await PasteText(missing.ToString());
            missing.Clear();
        }

        for (int i = 0; i < text.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            char c = text[i];
            string unit = char.IsHighSurrogate(c) && i + 1 < text.Length ? text.Substring(i++, 2) : c.ToString();

            if (unit == "\n") { await FlushMissing(); await Press(KEY_ENTER, newline); }
            else if (unit == "\t") { await FlushMissing(); await Press(KEY_TAB, Mods.None); }
            else if (unit.Length == 1 && Keymap.Find(Keymap.KeysymFor(c)) is { } k)
            {
                await FlushMissing();
                var mods = LevelKeys(k.Level);
                foreach (var m in mods) Key(m, true);
                Key(k.Evdev, true);
                await Task.Delay(human != null ? rnd.Next(15, 41) : 4, ct);
                Key(k.Evdev, false);
                for (int j = mods.Length - 1; j >= 0; j--) Key(mods[j], false);
                await Task.Delay(human != null ? 0 : mods.Length > 0 ? 14 : 8, ct);
            }
            else if (Current == Backend.XTest)
            {
                await FlushMissing();
                TypeRemapped(char.ConvertToUtf32(unit, 0));
                await Task.Delay(12, ct);
            }
            else missing.Append(unit);

            if (human is double mean)
            {
                double delay = mean * (0.55 + rnd.NextDouble() * 0.95);
                if (c == ' ') delay *= 1.0 + rnd.NextDouble() * 0.5;
                if (".,;:!?".Contains(c)) delay += mean * (1.2 + rnd.NextDouble() * 1.8);
                if (rnd.Next(45) == 0) delay += 250 + rnd.NextDouble() * 550;
                await Task.Delay((int)delay, ct);
            }
        }
        await FlushMissing();
    }

    /// Modificateurs à tenir pour un niveau : 1 Maj, 2 AltGr, 3 AltGr+Maj.
    private static int[] LevelKeys(int level) => level switch
    {
        1 => [KEY_LEFTSHIFT],
        2 => [KEY_RIGHTALT],
        3 => [KEY_RIGHTALT, KEY_LEFTSHIFT],
        _ => [],
    };

    /// XTest : attribue un instant le caractère à une touche libre, la frappe, puis rend la touche (comme xdotool).
    private static unsafe void TypeRemapped(int codepoint)
    {
        nint keysym = codepoint is >= 0x20 and <= 0x7E or >= 0xA0 and <= 0xFF ? codepoint : 0x01000000 | codepoint;
        X11.With(d =>
        {
            int spare = SpareKeycode(d);
            if (spare == 0) return;
            nint* syms = stackalloc nint[2] { keysym, keysym };
            X11.XChangeKeyboardMapping(d, spare, 2, syms, 1);
            X11.XSync(d, 0);
            MarkBusy();
            X11.XTestFakeKeyEvent(d, (uint)spare, 1, 0);
            X11.XTestFakeKeyEvent(d, (uint)spare, 0, 0);
            X11.XSync(d, 0);
            Thread.Sleep(15);   // laisse l'application lire la touche avant de la rendre
            nint* none = stackalloc nint[2] { 0, 0 };
            X11.XChangeKeyboardMapping(d, spare, 2, none, 1);
            X11.XSync(d, 0);
        });
    }

    private static int spareCode;

    private static unsafe int SpareKeycode(nint d)
    {
        if (spareCode != 0) return spareCode;
        X11.XDisplayKeycodes(d, out int min, out int max);
        var p = X11.XGetKeyboardMapping(d, (byte)min, max - min + 1, out int per);
        if (p == 0) return 0;
        try
        {
            for (int code = max; code >= min; code--)
            {
                bool empty = true;
                for (int l = 0; l < per; l++) if (((nint*)p)[(code - min) * per + l] != 0) { empty = false; break; }
                if (empty) return spareCode = code;
            }
        }
        finally { X11.XFree(p); }
        return 0;
    }

    /// Colle du texte (presse-papiers puis Ctrl+V), en rendant ensuite l'ancien contenu.
    private static Task PasteText(string text) => Paster.Paste(text);

    /// Appuie sur une touche ou une combinaison : "Return", "ctrl+c", "ctrl+shift+Tab"…
    public static async Task KeyCombo(string combo, int repeat = 1)
    {
        var (code, mods) = Parse(combo);
        for (int i = 0; i < Math.Clamp(repeat, 1, 100); i++) await Press(code, mods);
    }

    public static async Task Hold(string combo, double seconds, CancellationToken ct)
    {
        var (code, mods) = Parse(combo);
        PressMods(mods, true);
        Key(code, true);
        try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds, 30)), ct); }
        finally
        {
            Key(code, false);
            PressMods(mods, false);
        }
    }

    public static Mods ModifierFlags(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Mods.None;
        var m = Mods.None;
        foreach (var part in text.ToLowerInvariant().Split('+'))
            if (ModNames.TryGetValue(part.Trim(), out var f)) m |= f;
        return m;
    }

    private static int[] ModKeys(Mods mods)
    {
        var keys = new List<int>();
        if (mods.HasFlag(Mods.Ctrl)) keys.Add(KEY_LEFTCTRL);
        if (mods.HasFlag(Mods.Alt)) keys.Add(KEY_LEFTALT);
        if (mods.HasFlag(Mods.Shift)) keys.Add(KEY_LEFTSHIFT);
        if (mods.HasFlag(Mods.Win)) keys.Add(KEY_LEFTMETA);
        return keys.ToArray();
    }

    private static void PressMods(Mods mods, bool down)
    {
        var keys = ModKeys(mods);
        if (!down) Array.Reverse(keys);
        foreach (var k in keys) Key(k, down);
    }

    private static async Task Press(int evdev, Mods mods)
    {
        PressMods(mods, true);
        Key(evdev, true);
        await Task.Delay(15);
        Key(evdev, false);
        PressMods(mods, false);
        await Task.Delay(35);
    }

    /// Ctrl + une touche, en relâchant d'abord (pour l'app visée) les autres modificateurs tenus par l'utilisateur.
    public static async Task CtrlChord(int vk)
    {
        Key(KEY_LEFTCTRL, true);
        var held = new[] { Vk.LShift, Vk.RShift, Vk.LAlt, Vk.RAlt, Vk.LWin, Vk.RWin }.Where(Keymap.IsDown).ToArray();
        foreach (var h in held) Key(Code(h), false);
        int c = Code(vk);
        Key(c, true);
        await Task.Delay(15);
        Key(c, false);
        Key(KEY_LEFTCTRL, false);
        await Task.Delay(30);
    }

    private static readonly Dictionary<string, Mods> ModNames = new()
    {
        ["ctrl"] = Mods.Ctrl, ["control"] = Mods.Ctrl,
        ["shift"] = Mods.Shift,
        ["alt"] = Mods.Alt, ["option"] = Mods.Alt, ["opt"] = Mods.Alt,
        ["super"] = Mods.Win, ["win"] = Mods.Win, ["meta"] = Mods.Win, ["cmd"] = Mods.Win, ["command"] = Mods.Win,
    };

    private static readonly Dictionary<string, int> Named = new()
    {
        ["return"] = Vk.Return, ["enter"] = Vk.Return, ["kp_enter"] = Vk.Return,
        ["tab"] = Vk.Tab, ["space"] = Vk.Space, ["backspace"] = Vk.Back, ["delete"] = Vk.Delete, ["insert"] = Vk.Insert,
        ["escape"] = Vk.Escape, ["esc"] = Vk.Escape,
        ["left"] = Vk.Left, ["right"] = Vk.Right, ["up"] = Vk.Up, ["down"] = Vk.Down,
        ["home"] = Vk.Home, ["end"] = Vk.End, ["page_up"] = Vk.PageUp, ["prior"] = Vk.PageUp,
        ["page_down"] = Vk.PageDown, ["next"] = Vk.PageDown,
        ["super_l"] = Vk.LWin, ["super_r"] = Vk.RWin, ["win"] = Vk.LWin, ["super"] = Vk.LWin,
        ["menu"] = Vk.Apps, ["print"] = 0x2C, ["caps_lock"] = 0x14,
        ["ctrl"] = Vk.LCtrl, ["control_l"] = Vk.LCtrl, ["shift"] = Vk.LShift, ["alt"] = Vk.LAlt,
        ["audiomute"] = 0xAD, ["audiolowervolume"] = 0xAE, ["audioraisevolume"] = 0xAF,
        ["audionext"] = 0xB0, ["audioprev"] = 0xB1, ["audiostop"] = 0xB2, ["audioplay"] = 0xB3,
    };

    private static (int Evdev, Mods) Parse(string combo)
    {
        var parts = combo.Split('+').Select(p => p.Trim()).ToList();
        // « ctrl++ » : la touche « + » elle-même.
        if (combo.EndsWith("++")) { parts = parts.Where(p => p.Length > 0).ToList(); parts.Add("+"); }
        var keyName = parts.LastOrDefault();
        if (string.IsNullOrEmpty(keyName)) throw new UnknownKeyException(combo);
        var mods = Mods.None;
        foreach (var m in parts.Take(parts.Count - 1))
        {
            if (!ModNames.TryGetValue(m.ToLowerInvariant(), out var f)) throw new UnknownKeyException(m);
            mods |= f;
        }
        var lower = keyName.ToLowerInvariant();
        if (lower.StartsWith("xf86")) lower = lower[4..];
        if (Named.TryGetValue(lower, out var vk) && Keymap.EvdevFromVk(vk) is > 0 and var code) return (code, mods);
        if (lower.Length >= 2 && lower[0] == 'f' && int.TryParse(lower[1..], out var fn) && fn is >= 1 and <= 24
            && Keymap.EvdevFromVk(Vk.F1 + fn - 1) is > 0 and var fcode)
            return (fcode, mods);
        if (keyName.Length == 1)
        {
            // Correspondance caractère → touche pour la disposition active (AZERTY, QWERTY…).
            char c = keyName[0];
            if (char.IsLetter(c) && Keymap.Find(Keymap.KeysymFor(char.ToLowerInvariant(c))) is { Level: 0 } low) return (low.Evdev, mods);
            if (Keymap.Find(Keymap.KeysymFor(c)) is { } k)
            {
                if (k.Level is 1 or 3) mods |= Mods.Shift;
                if (k.Level >= 2) mods |= Mods.Ctrl | Mods.Alt;
                return (k.Evdev, mods);
            }
        }
        // Nom de keysym X (« XF86AudioPlay », « KP_Add »…).
        if (Current == Backend.XTest || X11.Available)
        {
            var ks = X11.XStringToKeysym(keyName);
            if (ks != 0)
            {
                int xcode = X11.With(d => (int)X11.XKeysymToKeycode(d, ks), 0);
                if (xcode > 8) return (xcode - 8, mods);
            }
        }
        throw new UnknownKeyException(keyName);
    }

    // MARK: Périphérique virtuel (uinput)

    private static unsafe partial class Uinput
    {
        private const string Path = "/dev/uinput";
        private const int O_WRONLY = 1, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;
        private const ulong UI_SET_EVBIT = 0x40045564, UI_SET_KEYBIT = 0x40045565, UI_SET_RELBIT = 0x40045566,
            UI_SET_ABSBIT = 0x40045567, UI_SET_PROPBIT = 0x4004556e, UI_DEV_SETUP = 0x405c5503, UI_ABS_SETUP = 0x401c5504,
            UI_DEV_CREATE = 0x5501, UI_DEV_DESTROY = 0x5502;
        private const ushort EV_SYN = 0, EV_KEY = 1, EV_REL = 2, EV_ABS = 3, REL_HWHEEL = 6, REL_WHEEL = 8,
            ABS_X = 0, ABS_Y = 1, BTN_LEFT = 0x110, BTN_RIGHT = 0x111, BTN_MIDDLE = 0x112;
        private const int AbsMax = 65535;

        [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
        private static partial int Open(string path, int flags);
        [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)] private static partial int Ioctl(int fd, ulong request, int value);
        [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)] private static partial int IoctlPtr(int fd, ulong request, void* arg);
        [LibraryImport("libc", EntryPoint = "write", SetLastError = true)] private static partial nint Write(int fd, void* buf, nint count);
        [LibraryImport("libc", EntryPoint = "close")] private static partial int Close(int fd);
        [LibraryImport("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8)] private static partial int Access(string path, int mode);

        private static readonly object Gate = new();
        private static int keyboard = -1, pointer = -1;
        private static bool failed;
        private static Native.RECT desktop;

        public static bool Writable
        {
            get { try { return File.Exists(Path) && Access(Path, 2) == 0; } catch { return false; } }
        }

        private static int Create(string name, bool isPointer)
        {
            int fd = Open(Path, O_WRONLY | O_NONBLOCK | O_CLOEXEC);
            if (fd < 0) { Log.Error($"Ouverture de {Path} impossible (errno {Marshal.GetLastPInvokeError()})"); return -1; }
            if (isPointer)
            {
                Ioctl(fd, UI_SET_EVBIT, EV_KEY);
                foreach (var b in new[] { BTN_LEFT, BTN_RIGHT, BTN_MIDDLE }) Ioctl(fd, UI_SET_KEYBIT, b);
                Ioctl(fd, UI_SET_EVBIT, EV_REL);
                Ioctl(fd, UI_SET_RELBIT, REL_WHEEL);
                Ioctl(fd, UI_SET_RELBIT, REL_HWHEEL);
                Ioctl(fd, UI_SET_EVBIT, EV_ABS);
                Ioctl(fd, UI_SET_ABSBIT, ABS_X);
                Ioctl(fd, UI_SET_ABSBIT, ABS_Y);
                Ioctl(fd, UI_SET_PROPBIT, 0);   // INPUT_PROP_POINTER
                byte* abs = stackalloc byte[28];
                foreach (var axis in new[] { ABS_X, ABS_Y })
                {
                    new Span<byte>(abs, 28).Clear();
                    *(ushort*)abs = axis;
                    *(int*)(abs + 8) = 0;          // minimum
                    *(int*)(abs + 12) = AbsMax;    // maximum
                    IoctlPtr(fd, UI_ABS_SETUP, abs);
                }
            }
            else
            {
                Ioctl(fd, UI_SET_EVBIT, EV_KEY);
                for (int k = 1; k < 249; k++) Ioctl(fd, UI_SET_KEYBIT, k);
            }
            byte* setup = stackalloc byte[92];
            new Span<byte>(setup, 92).Clear();
            *(ushort*)setup = 0x06;                       // BUS_VIRTUAL
            *(ushort*)(setup + 2) = 0x1CA6;               // vendor
            *(ushort*)(setup + 4) = (ushort)(isPointer ? 2 : 1);
            *(ushort*)(setup + 6) = 1;
            var bytes = System.Text.Encoding.ASCII.GetBytes(name);
            for (int i = 0; i < Math.Min(bytes.Length, 79); i++) setup[8 + i] = bytes[i];
            if (IoctlPtr(fd, UI_DEV_SETUP, setup) < 0 || Ioctl(fd, UI_DEV_CREATE, 0) < 0)
            {
                Log.Error($"Création du périphérique virtuel impossible (errno {Marshal.GetLastPInvokeError()})");
                Close(fd);
                return -1;
            }
            return fd;
        }

        /// Nom de nos périphériques : l'écoute des touches (evdev) les ignore.
        public const string NamePrefix = "Intelligent Cursor virtual";

        private static bool Ensure()
        {
            if (keyboard >= 0 && pointer >= 0) return true;
            if (failed) return false;
            keyboard = Create(NamePrefix + " keyboard", false);
            pointer = Create(NamePrefix + " pointer", true);
            if (keyboard < 0 || pointer < 0) { failed = true; return false; }
            // Le compositeur met un instant à adopter un nouveau périphérique : sans cette pause, les premiers
            // événements seraient perdus.
            Thread.Sleep(350);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Destroy();
            return true;
        }

        public static void Destroy()
        {
            lock (Gate)
            {
                foreach (var fd in new[] { keyboard, pointer })
                    if (fd >= 0) { Ioctl(fd, UI_DEV_DESTROY, 0); Close(fd); }
                keyboard = pointer = -1;
            }
        }

        private static void Emit(int fd, ushort type, ushort code, int value)
        {
            byte* ev = stackalloc byte[24];
            new Span<byte>(ev, 24).Clear();
            *(ushort*)(ev + 16) = type;
            *(ushort*)(ev + 18) = code;
            *(int*)(ev + 20) = value;
            Write(fd, ev, 24);
        }

        private static void Sync(int fd) => Emit(fd, EV_SYN, 0, 0);

        public static void Key(int code, bool down)
        {
            lock (Gate)
            {
                if (!Ensure()) return;
                Emit(keyboard, EV_KEY, (ushort)code, down ? 1 : 0);
                Sync(keyboard);
            }
        }

        public static void Button(int button, bool down)
        {
            lock (Gate)
            {
                if (!Ensure()) return;
                ushort code = button switch { 3 => BTN_RIGHT, 2 => BTN_MIDDLE, _ => BTN_LEFT };
                Emit(pointer, EV_KEY, code, down ? 1 : 0);
                Sync(pointer);
            }
        }

        /// Position absolue, rapportée à l'ensemble des écrans (le compositeur étend la plage à tout le bureau).
        public static void MoveTo(int x, int y)
        {
            lock (Gate)
            {
                if (!Ensure()) return;
                if (desktop.Width == 0 || desktop.Height == 0)
                {
                    var screens = X11.Screens();
                    if (screens.Count == 0) return;
                    desktop = new Native.RECT
                    {
                        Left = screens.Min(s => s.Left), Top = screens.Min(s => s.Top),
                        Right = screens.Max(s => s.Right), Bottom = screens.Max(s => s.Bottom),
                    };
                }
                int ax = (int)Math.Round((x - desktop.Left) * (double)AbsMax / Math.Max(1, desktop.Width - 1));
                int ay = (int)Math.Round((y - desktop.Top) * (double)AbsMax / Math.Max(1, desktop.Height - 1));
                Emit(pointer, EV_ABS, ABS_X, Math.Clamp(ax, 0, AbsMax));
                Emit(pointer, EV_ABS, ABS_Y, Math.Clamp(ay, 0, AbsMax));
                Sync(pointer);
            }
        }

        public static void Wheel(bool horizontal, int clicks)
        {
            lock (Gate)
            {
                if (!Ensure()) return;
                for (int i = 0; i < Math.Abs(clicks); i++)
                {
                    Emit(pointer, EV_REL, horizontal ? REL_HWHEEL : REL_WHEEL, Math.Sign(clicks));
                    Sync(pointer);
                }
            }
        }

        /// Les écrans ont changé : recalculer la plage.
        public static void ScreensChanged() { lock (Gate) desktop = default; }
    }

    public static string VirtualDevicePrefix => Uinput.NamePrefix;
    public static void ScreensChanged() => Uinput.ScreensChanged();
}
