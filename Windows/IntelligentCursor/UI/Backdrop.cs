using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IntelligentCursor;

/// Verre façon Liquid Glass : WPF ne sait pas flouter ce qu'il y a derrière une fenêtre transparente, alors on
/// copie la zone de l'écran sous la bulle (nos fenêtres sont exclues des captures), réduite, floutée et teintée
/// juste assez pour que le texte reste lisible. Posée en fond des panneaux à la bonne position, elle donne un verre
/// qui prend la couleur de ce qu'il y a dessous.
/// Niveaux (« level ») : -1 hors mode discret ; en mode discret, 0 invisible (pas de fond), 1 semi-invisible
/// (voile à peine perceptible), 2 semi-visible (verre clair), 3 visible (verre dépoli, sans ombre).
internal static class Backdrop
{
    private static bool Frosted(int level) => level is -1 or 3;

    /// Capture (thread quelconque) la zone `r` de l'écran, en pixels physiques. null en cas d'échec.
    public static BitmapSource? Capture(Native.RECT r, bool dark, int level)
    {
        // Taille d'un échantillon en pixels physiques (plus grand = plus flou, plus rapide). Flou fort à tous les
        // niveaux : le verre ne garde que les couleurs du dessous, jamais une copie nette (et décalée) de la page,
        // qui ferait des « doubles » du texte dès que la page défile ou que la bulle bouge.
        int cell = Frosted(level) ? 8 : 7;
        int w = Math.Max(1, r.Width / cell), h = Math.Max(1, r.Height / cell);
        if (r.Width <= 0 || r.Height <= 0) return null;
        byte[] px;
        int stride;
        try
        {
            using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                var dst = g.GetHdc();
                var screen = GetDC(0);
                try
                {
                    // HALFTONE : moyenne de chaque bloc (déjà un premier flou), au lieu d'un pixel sur huit.
                    SetStretchBltMode(dst, HALFTONE);
                    SetBrushOrgEx(dst, 0, 0, 0);
                    if (!StretchBlt(dst, 0, 0, w, h, screen, r.Left, r.Top, r.Width, r.Height, SRCCOPY)) return null;
                }
                finally
                {
                    ReleaseDC(0, screen);
                    g.ReleaseHdc(dst);
                }
            }
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                stride = data.Stride;
                px = new byte[stride * h];
                Marshal.Copy(data.Scan0, px, 0, px.Length);
            }
            finally { bmp.UnlockBits(data); }
        }
        catch (Exception e)
        {
            Log.Error("Capture du fond de la bulle", e);
            return null;
        }

        // Flou (passes de moyenne glissante ≈ flou gaussien), puis teinte.
        for (int pass = 0; pass < 3; pass++) BoxBlur(px, w, h, stride, 1);
        // Visible : verre dépoli. Semi-visible : verre clair, la couleur du dessous passe presque entière.
        // Semi-invisible : simple voile, très transparent, à peine assombri (ou éclairci) pour le texte.
        if (Frosted(level)) Tint(px, w, h, stride, dark, minVeil: 0.28, maxVeil: 0.9, saturation: 1.25, alpha: 0xF4);
        else if (level == 2) Tint(px, w, h, stride, dark, minVeil: 0.06, maxVeil: 0.5, saturation: 1.15, alpha: 0xB8);
        else Tint(px, w, h, stride, dark, minVeil: 0, maxVeil: 0.35, saturation: 1.0, alpha: 0x58);

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
        src.Freeze();
        return src;
    }

    /// Pinceau qui place l'image capturée (`image`, couvrant `imageRect` en coordonnées locales) à sa place.
    public static ImageBrush Brush(BitmapSource image, System.Windows.Rect imageRect)
    {
        var b = new ImageBrush(image)
        {
            Stretch = Stretch.Fill,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = imageRect,
            TileMode = TileMode.None,
        };
        RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.HighQuality);
        b.Freeze();
        return b;
    }

    /// Fond de secours (avant la première capture, ou exclusion des captures indisponible) : translucide.
    public static System.Windows.Media.Brush Fallback(bool dark, int level)
    {
        if (level == 0) return System.Windows.Media.Brushes.Transparent;   // reste cliquable
        byte a = Frosted(level) ? (byte)0xB8 : level == 2 ? (byte)0x70 : (byte)0x30;
        return Theme.Frozen(dark ? System.Windows.Media.Color.FromArgb(a, 0x22, 0x22, 0x28)
                                 : System.Windows.Media.Color.FromArgb((byte)Math.Min(255, a + 12), 0xF6, 0xF6, 0xF8));
    }

    // MARK: Traitement de l'image

    private static void BoxBlur(byte[] px, int w, int h, int stride, int radius)
    {
        var tmp = new byte[px.Length];
        // Horizontal
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int b = 0, g = 0, r = 0, n = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int xx = Math.Clamp(x + k, 0, w - 1), i = y * stride + xx * 4;
                    b += px[i]; g += px[i + 1]; r += px[i + 2]; n++;
                }
                int o = y * stride + x * 4;
                tmp[o] = (byte)(b / n); tmp[o + 1] = (byte)(g / n); tmp[o + 2] = (byte)(r / n);
            }
        // Vertical
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int b = 0, g = 0, r = 0, n = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int yy = Math.Clamp(y + k, 0, h - 1), i = yy * stride + x * 4;
                    b += tmp[i]; g += tmp[i + 1]; r += tmp[i + 2]; n++;
                }
                int o = y * stride + x * 4;
                px[o] = (byte)(b / n); px[o + 1] = (byte)(g / n); px[o + 2] = (byte)(r / n);
            }
    }

    /// Couleurs un peu ravivées, puis voile vers la teinte du thème juste assez pour que le texte reste lisible :
    /// un fond déjà sombre (thème sombre) ou clair (thème clair) garde presque toute sa couleur.
    private static void Tint(byte[] px, int w, int h, int stride, bool dark, double minVeil, double maxVeil, double saturation, byte alpha)
    {
        double baseC = dark ? 0.12 : 0.97;           // teinte du voile
        double limit = dark ? 0.40 : 0.66;           // luminance max (sombre) / min (clair) sous le texte
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * stride + x * 4;
                double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                double l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                r = l + (r - l) * saturation; g = l + (g - l) * saturation; b = l + (b - l) * saturation;
                double t = dark
                    ? (l > limit ? (l - limit) / Math.Max(0.01, l - baseC) : 0)
                    : (l < limit ? (limit - l) / Math.Max(0.01, baseC - l) : 0);
                t = Math.Clamp(Math.Max(t, minVeil), 0, maxVeil);
                px[i] = To8(b + (baseC - b) * t);
                px[i + 1] = To8(g + (baseC - g) * t);
                px[i + 2] = To8(r + (baseC - r) * t);
                px[i + 3] = alpha;
            }
    }

    private static byte To8(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);

    // MARK: Win32

    private const int HALFTONE = 4;
    private const uint SRCCOPY = 0x00CC0020;

    [DllImport("user32.dll")] private static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hWnd, nint hDC);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint hdc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(nint hdc, int x, int y, nint lppt);
    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(nint hdcDest, int xDest, int yDest, int wDest, int hDest,
        nint hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
}

/// Verre vivant d'une fenêtre : capture régulière de ce qu'il y a sous elle et fond de chaque panneau aligné sur
/// l'écran, y compris pendant ses déplacements (marge autour de la capture) et ses animations d'échelle.
internal sealed class LiveGlass
{
    private readonly Window window;
    private readonly Func<IEnumerable<Border>> panels;
    private nint hwnd;
    private bool excluded;
    private BitmapSource? image;
    private Native.RECT imageRect;      // zone capturée, pixels physiques
    private int imageLevel;
    private bool busy, dirty;
    private long last;
    private readonly Dictionary<Border, System.Windows.Rect> placed = new();
    private System.Windows.Media.Brush? fallback;
    private int fallbackLevel = int.MinValue;

    /// -1 hors mode discret ; 0 à 3 en mode discret (de invisible à visible).
    public int Level { get; set; } = -1;
    /// Intervalle entre deux captures quand rien ne bouge (le contenu dessous change : défilement, vidéo…).
    public int IntervalMs { get; set; } = 300;

    public LiveGlass(Window window, Func<IEnumerable<Border>> panels)
    {
        this.window = window;
        this.panels = panels;
    }

    /// `excludedFromCapture` : la fenêtre est invisible des captures (sinon : fond translucide simple).
    public void Attach(nint hwnd, bool excludedFromCapture)
    {
        this.hwnd = hwnd;
        excluded = excludedFromCapture;
    }

    /// La fenêtre a bougé ou changé : recapturer dès que possible.
    public void Invalidate() => dirty = true;

    /// Capture immédiate (à l'apparition : pas de flash d'un fond uni), puis placement.
    public void CaptureNow()
    {
        if (Level != 0 && excluded && hwnd != 0 && Native.GetWindowRect(hwnd, out var r))
        {
            var area = Inflate(r);
            if (Backdrop.Capture(area, Theme.Dark, Level) is BitmapSource img) Set(img, area, Level);
            last = Environment.TickCount64;
            dirty = false;
        }
        Place();
    }

    /// À appeler à chaque image (~60 Hz) tant que la fenêtre est visible.
    public void Tick()
    {
        long now = Environment.TickCount64;
        bool modeChanged = image != null && imageLevel != Level;
        if (Level != 0 && excluded && hwnd != 0 && !busy && (modeChanged || now - last > (dirty ? 70 : IntervalMs)))
        {
            busy = true;
            dirty = false;
            last = now;
            if (Native.GetWindowRect(hwnd, out var r))
            {
                var area = Inflate(r);
                bool dark = Theme.Dark;
                int level = Level;
                Task.Run(() => Backdrop.Capture(area, dark, level)).ContinueWith(t =>
                {
                    busy = false;
                    if (t.IsCompletedSuccessfully && t.Result is BitmapSource img) Set(img, area, level);
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
            else busy = false;
        }
        Place();
    }

    private void Set(BitmapSource img, Native.RECT area, int level)
    {
        image = img;
        imageRect = area;
        imageLevel = level;
        placed.Clear();
    }

    /// Marge autour de la fenêtre : un panneau qui suit la souris reste couvert entre deux captures.
    private Native.RECT Inflate(Native.RECT r)
    {
        int m = (int)(120 * Scale);
        return new Native.RECT { Left = r.Left - m, Top = r.Top - m, Right = r.Right + m, Bottom = r.Bottom + m };
    }

    private double Scale => hwnd != 0 ? Math.Max(1, Native.GetDpiForWindow(hwnd)) / 96.0 : 1;

    /// Pose l'image sous chaque panneau visible, alignée sur l'écran.
    public void Place()
    {
        bool usable = Level != 0 && image != null && excluded && imageLevel == Level && hwnd != 0 && Native.GetWindowRect(hwnd, out _);
        System.Windows.Rect area = default;
        if (usable)
        {
            Native.GetWindowRect(hwnd, out var cur);
            double s = Scale;
            area = new System.Windows.Rect((imageRect.Left - cur.Left) / s, (imageRect.Top - cur.Top) / s,
                imageRect.Width / s, imageRect.Height / s);
        }
        foreach (var p in panels())
        {
            if (p.Visibility != Visibility.Visible) continue;
            if (!usable)
            {
                if (fallback == null || fallbackLevel != Level) { fallback = Backdrop.Fallback(Theme.Dark, Level); fallbackLevel = Level; }
                if (p.Background != fallback) p.Background = fallback;
                placed.Remove(p);
                continue;
            }
            System.Windows.Rect local;
            try { local = window.TransformToDescendant(p)?.TransformBounds(area) ?? System.Windows.Rect.Empty; }
            catch (InvalidOperationException) { continue; }
            if (local.IsEmpty) continue;
            if (placed.TryGetValue(p, out var old) && Math.Abs(old.X - local.X) < 0.25 && Math.Abs(old.Y - local.Y) < 0.25
                && Math.Abs(old.Width - local.Width) < 0.25 && Math.Abs(old.Height - local.Height) < 0.25
                && p.Background is ImageBrush) continue;
            placed[p] = local;
            p.Background = Backdrop.Brush(image!, local);
        }
    }
}
