using System.Collections.Concurrent;

namespace IntelligentCursor;

/// Correspondance entre les codes de touches Linux (evdev ; X11 = evdev + 8) et les codes « VK » de Windows,
/// que le code partagé (raccourcis, commandes) utilise partout. Lettres selon la disposition active
/// (comme Windows : la touche A d'un clavier AZERTY donne VK_A), le reste selon la position.
internal static unsafe class Keymap
{
    // evdev → VK (positionnel).
    private static readonly Dictionary<int, int> Positional = new()
    {
        [1] = Vk.Escape, [14] = Vk.Back, [15] = Vk.Tab, [28] = Vk.Return, [57] = Vk.Space,
        [2] = 0x31, [3] = 0x32, [4] = 0x33, [5] = 0x34, [6] = 0x35, [7] = 0x36, [8] = 0x37, [9] = 0x38, [10] = 0x39, [11] = 0x30,
        [16] = 'Q', [17] = 'W', [18] = 'E', [19] = 'R', [20] = 'T', [21] = 'Y', [22] = 'U', [23] = 'I', [24] = 'O', [25] = 'P',
        [30] = 'A', [31] = 'S', [32] = 'D', [33] = 'F', [34] = 'G', [35] = 'H', [36] = 'J', [37] = 'K', [38] = 'L',
        [44] = 'Z', [45] = 'X', [46] = 'C', [47] = 'V', [48] = 'B', [49] = 'N', [50] = 'M',
        [12] = 0xBD, [13] = 0xBB, [26] = 0xDB, [27] = 0xDD, [39] = 0xBA, [40] = 0xDE, [41] = 0xC0, [43] = 0xDC,
        [51] = 0xBC, [52] = 0xBE, [53] = 0xBF, [86] = 0xE2,
        [29] = Vk.LCtrl, [97] = Vk.RCtrl, [42] = Vk.LShift, [54] = Vk.RShift, [56] = Vk.LAlt, [100] = Vk.RAlt,
        [125] = Vk.LWin, [126] = Vk.RWin, [127] = Vk.Apps, [139] = Vk.Apps,
        [58] = 0x14, [69] = 0x90, [70] = 0x91, [99] = 0x2C, [119] = 0x13,
        [102] = Vk.Home, [103] = Vk.Up, [104] = Vk.PageUp, [105] = Vk.Left, [106] = Vk.Right, [107] = Vk.End,
        [108] = Vk.Down, [109] = Vk.PageDown, [110] = Vk.Insert, [111] = Vk.Delete,
        [55] = 0x6A, [74] = 0x6D, [78] = 0x6B, [83] = 0x6E, [98] = 0x6F, [96] = Vk.Return,
        [71] = 0x67, [72] = 0x68, [73] = 0x69, [75] = 0x64, [76] = 0x65, [77] = 0x66, [79] = 0x61, [80] = 0x62, [81] = 0x63, [82] = 0x60,
        [113] = 0xAD, [114] = 0xAE, [115] = 0xAF, [163] = 0xB0, [165] = 0xB1, [166] = 0xB2, [164] = 0xB3,
        [158] = 0xA6, [159] = 0xA7, [173] = 0xA8, [217] = 0xAA, [156] = 0xAB, [172] = 0xAC, [142] = 0x5F,
    };

    private static readonly Dictionary<int, int> ToEvdevPositional = Positional
        .GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.Min(p => p.Key));

    static Keymap()
    {
        for (int i = 0; i < 10; i++) Positional[59 + i] = Vk.F1 + i;          // F1–F10
        Positional[87] = Vk.F1 + 10; Positional[88] = Vk.F1 + 11;             // F11, F12
        for (int i = 0; i < 12; i++) Positional[183 + i] = Vk.F1 + 12 + i;    // F13–F24
        ToEvdevPositional = Positional.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.Min(p => p.Key));
    }

    private static int[]? layoutLetters;     // evdev → lettre de la disposition (0 si aucune)
    private static nint[]? keysyms;          // table X : (keycode - min) * per + niveau
    private static int minCode, maxCode, per;
    private static DateTime loadedAt;

    /// Recharge la disposition (changement de langue du clavier) au plus toutes les 5 s.
    private static void EnsureLayout()
    {
        if (keysyms != null && DateTime.Now - loadedAt < TimeSpan.FromSeconds(5)) return;
        loadedAt = DateTime.Now;
        X11.With(d =>
        {
            X11.XDisplayKeycodes(d, out int min, out int max);
            var p = X11.XGetKeyboardMapping(d, (byte)min, max - min + 1, out int n);
            if (p == 0) return;
            var table = new nint[(max - min + 1) * n];
            for (int i = 0; i < table.Length; i++) table[i] = ((nint*)p)[i];
            X11.XFree(p);
            minCode = min; maxCode = max; per = n; keysyms = table;
            var letters = new int[256];
            for (int code = Math.Max(min, 8); code <= Math.Min(max, 255 + 8) && code - 8 < 256; code++)
            {
                var ks = table[(code - min) * n];
                if (ks >= 'a' && ks <= 'z') letters[code - 8] = (int)ks - 'a' + 'A';
                else if (ks >= 'A' && ks <= 'Z') letters[code - 8] = (int)ks;
            }
            layoutLetters = letters;
        });
    }

    /// Code VK d'une touche evdev (0 si inconnue).
    public static int VkFromEvdev(int code)
    {
        EnsureLayout();
        if (layoutLetters is { } l && code >= 0 && code < l.Length && l[code] != 0 && !IsDigitRow(code)) return l[code];
        return Positional.TryGetValue(code, out var vk) ? vk : 0;
    }

    private static bool IsDigitRow(int code) => code is >= 2 and <= 11;

    /// Code evdev d'un VK (0 si inconnu).
    public static int EvdevFromVk(int vk)
    {
        EnsureLayout();
        if (vk is >= 'A' and <= 'Z' && layoutLetters is { } l)
            for (int c = 0; c < l.Length; c++) if (l[c] == vk && !IsDigitRow(c)) return c;
        if (vk == Vk.Ctrl) vk = Vk.LCtrl;
        if (vk == Vk.Shift) vk = Vk.LShift;
        if (vk == Vk.Alt) vk = Vk.LAlt;
        return ToEvdevPositional.TryGetValue(vk, out var code) ? code : 0;
    }

    /// Keysym X d'un caractère Unicode.
    public static nint KeysymFor(char c)
    {
        if (c == '\n') return 0xFF0D;
        if (c == '\t') return 0xFF09;
        if (c == '\b') return 0xFF08;
        if (c >= 0x20 && c <= 0x7E || c >= 0xA0 && c <= 0xFF) return c;
        return 0x01000000 | c;
    }

    /// Touche (evdev) et niveau (0 normal, 1 Maj, 2 AltGr, 3 AltGr+Maj) qui produisent ce keysym, ou null.
    public static (int Evdev, int Level)? Find(nint keysym)
    {
        EnsureLayout();
        if (keysyms is not { } t) return null;
        (int, int)? best = null;
        for (int code = minCode; code <= maxCode; code++)
            for (int lv = 0; lv < Math.Min(per, 6); lv++)
            {
                if (t[(code - minCode) * per + lv] != keysym) continue;
                // Colonnes Xlib : 0 normal, 1 Maj, 2-3 groupe 2, 4 AltGr, 5 AltGr+Maj.
                int level = lv switch { 0 => 0, 1 => 1, 4 => 2, 5 => 3, _ => -1 };
                if (level < 0) continue;
                if (best == null || level < best.Value.Item2) best = (code - 8, level);
            }
        return best;
    }

    /// Caractère produit par un VK sans modificateur (pour afficher « ; », « ù »…), 0 sinon.
    public static char CharFor(int vk)
    {
        EnsureLayout();
        int code = EvdevFromVk(vk);
        if (code == 0 || keysyms is not { } t) return '\0';
        int x = code + 8;
        if (x < minCode || x > maxCode) return '\0';
        var ks = t[(x - minCode) * per];
        if (ks >= 0x20 && ks <= 0xFF) return (char)ks;
        if ((ks & 0xFF000000) == 0x01000000) return (char)(ks & 0xFFFF);
        return '\0';
    }

    /// La disposition a-t-elle une touche AltGr (niveau 3) qui produit l'un de ces caractères ?
    public static bool HasAltGrFor(string chars) => chars.Any(c => Find(KeysymFor(c)) is { Level: >= 2 });

    // MARK: État des touches (rempli par HotkeyMonitor)

    private static readonly ConcurrentDictionary<int, bool> down = new();
    public static void SetDown(int vk, bool isDown) { if (isDown) down[vk] = true; else down.TryRemove(vk, out _); }
    public static bool IsDown(int vk) => down.ContainsKey(vk);
    public static void ClearState() => down.Clear();
}
