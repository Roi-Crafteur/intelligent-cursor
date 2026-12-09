using System.Runtime.InteropServices;
using static IntelligentCursor.Native;

namespace IntelligentCursor;

/// Pilote la souris et le clavier (SendInput). Coordonnées : pixels physiques du bureau virtuel.
/// Chaque événement envoyé est marqué, pour que notre propre écoute clavier l'ignore.
internal static class InputController
{
    public const nint Marker = 0x1CA6E7;

    public sealed class UnknownKeyException(string key) : Exception($"Unknown key name: {key}");

    private static void Send(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(ushort vk, bool up, bool unicode = false, ushort scan = 0)
    {
        uint flags = up ? KEYEVENTF_KEYUP : 0;
        if (unicode) flags |= KEYEVENTF_UNICODE;
        else if (IsExtended(vk)) flags |= KEYEVENTF_EXTENDEDKEY;
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = unicode ? (ushort)0 : vk, wScan = unicode ? scan : (ushort)MapVirtualKey(vk, 0), dwFlags = flags, dwExtraInfo = Marker } },
        };
    }

    private static bool IsExtended(int vk) => vk is Vk.RCtrl or Vk.RAlt or Vk.Insert or Vk.Delete or Vk.Home or Vk.End
        or Vk.PageUp or Vk.PageDown or Vk.Left or Vk.Right or Vk.Up or Vk.Down or Vk.LWin or Vk.RWin or 0x6F or 0x90 or 0x2C;

    private static INPUT Mouse(uint flags, int x = 0, int y = 0, int data = 0) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags, dwExtraInfo = Marker } },
    };

    /// Appui bref sur une touche (sans attendre).
    public static void TapKeyRaw(int vk) => Send(Key((ushort)vk, false), Key((ushort)vk, true));

    /// Frappe « masque » (touche non attribuée) pendant qu'Alt ou Win est tenu, puis éventuellement le relâchement
    /// de cette touche (qu'on a retenu pour que le masque arrive avant) : voir Vk.Mask.
    public static void MaskModifier(int? thenRelease)
    {
        var inputs = new List<INPUT> { Key(Vk.Mask, false), Key(Vk.Mask, true) };
        if (thenRelease is int vk) inputs.Add(Key((ushort)vk, true));
        Send(inputs.ToArray());
    }

    public static void KeyDown(int vk) => Send(Key((ushort)vk, false));
    public static void KeyUp(int vk) => Send(Key((ushort)vk, true));

    // MARK: Souris

    public static (int X, int Y) CursorLocation
    {
        get { var p = Native.Cursor; return (p.X, p.Y); }
    }

    private static INPUT AbsMove(int x, int y)
    {
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN), vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN)), vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        int nx = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
        int ny = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
        return Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, nx, ny);
    }

    public static async Task Move(int x, int y)
    {
        Send(AbsMove(x, y));
        SetCursorPos(x, y);   // position exacte, même avec plusieurs écrans à des échelles différentes
        await Task.Delay(40);
    }

    public enum Button { Left, Right, Middle }

    public static async Task Click(Button button, (int X, int Y)? at, int count, Mods mods)
    {
        if (at is { } p) await Move(p.X, p.Y);
        var (down, up) = button switch
        {
            Button.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            Button.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
        };
        PressMods(mods, true);
        for (int i = 0; i < Math.Max(count, 1); i++)
        {
            Send(Mouse(down));
            await Task.Delay(20);
            Send(Mouse(up));
            await Task.Delay(50);
        }
        PressMods(mods, false);
    }

    public static void LeftButton(bool down) => Send(Mouse(down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP));

    public static async Task Drag((int X, int Y) a, (int X, int Y) b, Mods mods)
    {
        await Move(a.X, a.Y);
        PressMods(mods, true);
        Send(Mouse(MOUSEEVENTF_LEFTDOWN));
        await Task.Delay(30);
        const int steps = 16;
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            int x = (int)Math.Round(a.X + (b.X - a.X) * t), y = (int)Math.Round(a.Y + (b.Y - a.Y) * t);
            Send(AbsMove(x, y));
            SetCursorPos(x, y);
            await Task.Delay(12);
        }
        Send(Mouse(MOUSEEVENTF_LEFTUP));
        PressMods(mods, false);
        await Task.Delay(40);
    }

    public static async Task Scroll((int X, int Y)? at, string direction, int amount, Mods mods)
    {
        if (at is { } p) await Move(p.X, p.Y);
        int clicks = Math.Max(amount, 1) * 120;
        PressMods(mods, true);
        switch (direction)
        {
            case "up": Send(Mouse(MOUSEEVENTF_WHEEL, data: clicks)); break;
            case "down": Send(Mouse(MOUSEEVENTF_WHEEL, data: -clicks)); break;
            case "left": Send(Mouse(MOUSEEVENTF_HWHEEL, data: -clicks)); break;
            case "right": Send(Mouse(MOUSEEVENTF_HWHEEL, data: clicks)); break;
        }
        PressMods(mods, false);
        await Task.Delay(60);
    }

    // MARK: Clavier

    /// Tape du texte tel quel (indépendant de la disposition du clavier).
    public static async Task Type(string text, CancellationToken ct = default)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int li = 0; li < lines.Length; li++)
        {
            if (li > 0) { await Press(Vk.Return, Mods.None); }
            var line = lines[li];
            for (int i = 0; i < line.Length; i += 16)
            {
                ct.ThrowIfCancellationRequested();
                var chunk = line.Substring(i, Math.Min(16, line.Length - i));
                var inputs = new List<INPUT>();
                foreach (char c in chunk)
                {
                    inputs.Add(Key(0, false, true, c));
                    inputs.Add(Key(0, true, true, c));
                }
                Send(inputs.ToArray());
                await Task.Delay(12, ct);
            }
        }
    }

    /// Frappe « humaine » : caractère par caractère, rythme irrégulier, petites pauses après les espaces
    /// et la ponctuation, et de temps en temps une pause plus longue. Retour à la ligne : Maj+Entrée (n'envoie pas).
    public static async Task TypeHuman(string text, double meanDelay, CancellationToken ct = default)
    {
        var rnd = Random.Shared;
        text = text.Replace("\r\n", "\n");
        for (int i = 0; i < text.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            char c = text[i];
            if (c == '\n' || c == '\r')
            {
                await Press(Vk.Return, Mods.Shift);
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length)
            {
                // Emoji et autres caractères hors BMP : les deux moitiés ensemble.
                char lo = text[++i];
                Send(Key(0, false, true, c), Key(0, false, true, lo), Key(0, true, true, c), Key(0, true, true, lo));
            }
            else
            {
                Send(Key(0, false, true, c));
                await Task.Delay(rnd.Next(15, 41), ct);
                Send(Key(0, true, true, c));
            }
            double delay = meanDelay * (0.55 + rnd.NextDouble() * 0.95);
            if (c == ' ') delay *= 1.0 + rnd.NextDouble() * 0.5;
            if (".,;:!?".Contains(c)) delay += meanDelay * (1.2 + rnd.NextDouble() * 1.8);
            if (rnd.Next(45) == 0) delay += 250 + rnd.NextDouble() * 550;
            await Task.Delay((int)delay, ct);
        }
    }

    /// Tape du texte en appuyant sur les vraies touches (Maj, AltGr…) de la disposition active.
    /// Pour les machines virtuelles et bureaux à distance, qui ignorent les caractères « Unicode » injectés
    /// et ne lisent que les touches physiques (codes de balayage).
    public static async Task TypeKeystrokes(string text, CancellationToken ct = default)
    {
        var hkl = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
        foreach (char c in text.Replace("\r\n", "\n"))
        {
            ct.ThrowIfCancellationRequested();
            if (c == '\n') { await Press(Vk.Return, Mods.None); continue; }
            if (c == '\t') { await Press(Vk.Tab, Mods.None); continue; }
            short res = VkKeyScanEx(c, hkl);
            if (res == -1)
            {
                // Caractère absent du clavier (accent par touche morte…) : inséré tel quel.
                Send(Key(0, false, true, c), Key(0, true, true, c));
                await Task.Delay(10, ct);
                continue;
            }
            int vk = res & 0xFF, shift = (res >> 8) & 0xFF;
            var mods = new List<ushort>();
            if ((shift & 1) != 0) mods.Add(Vk.LShift);
            // Ctrl+Alt = AltGr : on envoie Alt droit, que la machine invitée comprend comme AltGr.
            if ((shift & 6) == 6) mods.Add(Vk.RAlt);
            else
            {
                if ((shift & 2) != 0) mods.Add(Vk.LCtrl);
                if ((shift & 4) != 0) mods.Add(Vk.LAlt);
            }
            var seq = new List<INPUT>();
            foreach (var m in mods) seq.Add(Key(m, false));
            seq.Add(Key((ushort)vk, false));
            seq.Add(Key((ushort)vk, true));
            for (int i = mods.Count - 1; i >= 0; i--) seq.Add(Key(mods[i], true));
            Send(seq.ToArray());
            await Task.Delay(mods.Count > 0 ? 18 : 10, ct);
        }
    }

    /// Appuie sur une touche ou une combinaison : "Return", "ctrl+c", "ctrl+shift+Tab"…
    public static async Task KeyCombo(string combo, int repeat = 1)
    {
        var (vk, mods) = Parse(combo);
        for (int i = 0; i < Math.Clamp(repeat, 1, 100); i++) await Press(vk, mods);
    }

    public static async Task Hold(string combo, double seconds, CancellationToken ct)
    {
        var (vk, mods) = Parse(combo);
        PressMods(mods, true);
        Send(Key((ushort)vk, false));
        try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds, 30)), ct); }
        finally
        {
            Send(Key((ushort)vk, true));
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

    private static void PressMods(Mods mods, bool down)
    {
        if (mods == Mods.None) return;
        var keys = new List<int>();
        if (mods.HasFlag(Mods.Ctrl)) keys.Add(Vk.LCtrl);
        if (mods.HasFlag(Mods.Alt)) keys.Add(Vk.LAlt);
        if (mods.HasFlag(Mods.Shift)) keys.Add(Vk.LShift);
        if (mods.HasFlag(Mods.Win)) keys.Add(Vk.LWin);
        if (!down) keys.Reverse();
        Send(keys.Select(k => Key((ushort)k, !down)).ToArray());
    }

    private static async Task Press(int vk, Mods mods)
    {
        PressMods(mods, true);
        Send(Key((ushort)vk, false));
        await Task.Delay(15);
        Send(Key((ushort)vk, true));
        PressMods(mods, false);
        await Task.Delay(35);
    }

    /// Ctrl + une touche, en relâchant d'abord (pour l'app visée) les autres modificateurs tenus par l'utilisateur.
    public static async Task CtrlChord(int vk)
    {
        Send(Key(Vk.LCtrl, false));
        var held = new[] { Vk.LShift, Vk.RShift, Vk.LAlt, Vk.RAlt, Vk.LWin, Vk.RWin }.Where(IsDown).ToArray();
        if (held.Length > 0) Send(held.Select(k => Key((ushort)k, true)).ToArray());
        Send(Key((ushort)vk, false));
        await Task.Delay(15);
        Send(Key((ushort)vk, true));
        Send(Key(Vk.LCtrl, true));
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
        ["menu"] = 0x5D, ["print"] = 0x2C, ["caps_lock"] = 0x14,
        ["ctrl"] = Vk.LCtrl, ["control_l"] = Vk.LCtrl, ["shift"] = Vk.LShift, ["alt"] = Vk.LAlt,
    };

    private static (int, Mods) Parse(string combo)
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
        if (Named.TryGetValue(lower, out var vk)) return (vk, mods);
        if (lower.Length >= 2 && lower[0] == 'f' && int.TryParse(lower[1..], out var fn) && fn is >= 1 and <= 24)
            return (Vk.F1 + fn - 1, mods);
        if (keyName.Length == 1)
        {
            // Correspondance caractère → touche pour la disposition active (AZERTY, QWERTY…).
            char c = keyName[0];
            var hkl = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
            short res = VkKeyScanEx(char.ToLowerInvariant(c), hkl);
            if (res != -1 && char.IsLetter(c)) return (res & 0xFF, mods);
            res = VkKeyScanEx(c, hkl);
            if (res != -1)
            {
                int shift = (res >> 8) & 0xFF;
                if ((shift & 1) != 0) mods |= Mods.Shift;
                if ((shift & 2) != 0) mods |= Mods.Ctrl;
                if ((shift & 4) != 0) mods |= Mods.Alt;
                return (res & 0xFF, mods);
            }
        }
        throw new UnknownKeyException(keyName);
    }
}
