using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IntelligentCursor;

/// Verre « caméléon » du mode discret : WPF ne sait pas flouter ce qu'il y a derrière une fenêtre transparente,
/// alors on copie la zone de l'écran sous la bulle (la bulle elle-même est exclue des captures), réduite, floutée
/// et légèrement teintée. Posée en fond des panneaux à la bonne position, elle donne l'effet d'un verre dépoli
/// qui prend la couleur de ce qu'il y a dessous.
internal static class Backdrop
{
    /// Taille d'un échantillon en pixels physiques (plus grand = plus flou, plus rapide).
    private const int Cell = 8;

    /// Capture (thread quelconque) la zone `r` de l'écran, en pixels physiques. null en cas d'échec.
    public static BitmapSource? Capture(Native.RECT r, bool dark)
    {
        int w = Math.Max(1, r.Width / Cell), h = Math.Max(1, r.Height / Cell);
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

        // Flou (deux passes de moyenne glissante ≈ flou gaussien), puis teinte.
        for (int pass = 0; pass < 2; pass++) BoxBlur(px, w, h, stride, 1);
        Tint(px, w, h, stride, dark);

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

    /// Fond de secours (exclusion des captures indisponible) : simplement plus transparent qu'en mode normal.
    public static System.Windows.Media.Brush Fallback(bool dark) =>
        Theme.Frozen(dark ? System.Windows.Media.Color.FromArgb(0xA8, 0x22, 0x22, 0x28) : System.Windows.Media.Color.FromArgb(0xB4, 0xF6, 0xF6, 0xF8));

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
    private static void Tint(byte[] px, int w, int h, int stride, bool dark)
    {
        double baseC = dark ? 0.12 : 0.97;           // teinte du voile
        double limit = dark ? 0.40 : 0.66;           // luminance max (sombre) / min (clair) sous le texte
        const double minVeil = 0.22, saturation = 1.18;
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
                t = Math.Clamp(Math.Max(t, minVeil), 0, 0.9);
                px[i] = To8(b + (baseC - b) * t);
                px[i + 1] = To8(g + (baseC - g) * t);
                px[i + 2] = To8(r + (baseC - r) * t);
                px[i + 3] = 0xF2;                    // un soupçon de vraie transparence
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
