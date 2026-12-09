namespace IntelligentCursor;

/// Équivalents Linux des quelques fonctions Win32 utilisées par le code partagé (Keys.cs, Assistant.cs…).
/// Coordonnées en pixels physiques, comme X11 et les positions de fenêtres d'Avalonia (PixelPoint).
internal static class Native
{
    public struct POINT { public int X, Y; }

    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
        public readonly bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
    }

    private static POINT last = new() { X = -1, Y = -1 };

    /// Dernière position connue (après un déplacement par l'app : sous Wayland, X11 ne la connaît pas toujours).
    public static void Remember(int x, int y) => last = new POINT { X = x, Y = y };

    /// Position du pointeur. Sous Wayland, X11 ne la connaît que lorsque le pointeur est au-dessus d'une
    /// fenêtre X11 : on garde alors la dernière position connue, ou le centre de l'écran principal.
    public static POINT Cursor
    {
        get
        {
            if (X11.Pointer() is { } p)
            {
                last = new POINT { X = p.X, Y = p.Y };
                return last;
            }
            if (last.X >= 0) return last;
            var s = X11.Screens().FirstOrDefault();
            return new POINT { X = s.Left + s.Width / 2, Y = s.Top + s.Height / 2 };
        }
    }

    /// Écran contenant le point : limites, zone utile (sans barres) et facteur d'échelle de l'interface.
    public static (RECT bounds, RECT work, double scale) MonitorAt(int x, int y)
    {
        var screens = X11.Screens();
        var b = screens.FirstOrDefault(s => s.Contains(x, y));
        if (b.Width == 0) b = screens.OrderBy(s => Distance(s, x, y)).First();
        var (work, scale) = Ui.WorkAreaAndScale(b);
        return (b, work, scale);
    }

    private static double Distance(RECT r, int x, int y)
    {
        double dx = Math.Max(Math.Max(r.Left - x, 0), x - r.Right), dy = Math.Max(Math.Max(r.Top - y, 0), y - r.Bottom);
        return dx * dx + dy * dy;
    }

    public static bool IsDown(int vk) => Keymap.IsDown(vk);

    // MARK: Disposition du clavier (utilisé par Keys.cs)

    public static nint GetKeyboardLayout(uint thread) => 0;

    /// Comme Win32 : VK dans l'octet bas, état des modificateurs dans l'octet haut (1 Maj, 6 AltGr), -1 si absent.
    public static short VkKeyScanEx(char c, nint layout)
    {
        if (Keymap.Find(Keymap.KeysymFor(c)) is not { } k) return -1;
        int vk = Keymap.VkFromEvdev(k.Evdev);
        if (vk == 0) return -1;
        int state = k.Level switch { 1 => 1, 2 => 6, 3 => 7, _ => 0 };
        return (short)(vk | (state << 8));
    }

    /// Seul le type 2 (VK → caractère) est utilisé.
    public static uint MapVirtualKey(uint code, uint type) => type == 2 ? Keymap.CharFor((int)code) : 0u;
}
