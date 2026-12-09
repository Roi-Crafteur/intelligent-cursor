using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace IntelligentCursor;

/// Une capture d'écran prête à envoyer à Claude. Coordonnées écran en pixels physiques.
internal sealed class CapturedFrame
{
    public required byte[] Jpeg { get; init; }
    /// Taille en pixels de l'image envoyée (après redimensionnement).
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// Écran capturé (pixels physiques, bureau virtuel).
    public required Native.RECT Screen { get; init; }
    /// Position du curseur dans l'image envoyée.
    public (int X, int Y)? CursorInImage { get; init; }
    public DateTime CapturedAt { get; init; } = DateTime.Now;

    /// Point de l'image (pixels, origine haut-gauche) → point écran (pixels physiques).
    public (int X, int Y) ScreenPoint(double x, double y)
    {
        x = Math.Clamp(x, 0, Width);
        y = Math.Clamp(y, 0, Height);
        return ((int)Math.Round(Screen.Left + x / Width * Screen.Width),
                (int)Math.Round(Screen.Top + y / Height * Screen.Height));
    }

    /// Point écran → point de l'image.
    public (int X, int Y) ImagePoint(int sx, int sy) =>
        ((int)Math.Round((sx - Screen.Left) / (double)Screen.Width * Width),
         (int)Math.Round((sy - Screen.Top) / (double)Screen.Height * Height));
}

/// Écran cible : celui sous la souris.
internal sealed record ScreenTarget(Native.RECT Bounds)
{
    public static ScreenTarget UnderMouse()
    {
        var p = Native.Cursor;
        return new ScreenTarget(Native.MonitorAt(p.X, p.Y).bounds);
    }
}

internal static class ScreenCapturer
{
    /// Capture l'écran `target`. Les fenêtres de l'app en sont exclues (SetWindowDisplayAffinity).
    public static Task<CapturedFrame> CaptureAsync(ScreenTarget target) => Task.Run(() => Capture(target));

    public static CapturedFrame Capture(ScreenTarget target)
    {
        var r = target.Bounds;
        using var raw = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(raw))
        {
            g.CopyFromScreen(r.Left, r.Top, 0, 0, new Size(r.Width, r.Height), CopyPixelOperation.SourceCopy);
            DrawCursor(g, r);
        }

        var (w, h) = FittedSize(r.Width, r.Height);
        Bitmap image = raw;
        Bitmap? resized = null;
        if (w != r.Width || h != r.Height)
        {
            resized = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(resized);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.DrawImage(raw, new Rectangle(0, 0, w, h));
            image = resized;
        }
        try
        {
            var jpeg = EncodeJpeg(image, 82);
            var p = Native.Cursor;
            (int, int)? cursor = null;
            if (r.Contains(p.X, p.Y))
                cursor = ((int)Math.Round((p.X - r.Left) / (double)r.Width * w), (int)Math.Round((p.Y - r.Top) / (double)r.Height * h));
            return new CapturedFrame { Jpeg = jpeg, Width = w, Height = h, Screen = r, CursorInImage = cursor };
        }
        finally
        {
            resized?.Dispose();
        }
    }

    /// Le curseur n'apparaît pas dans une copie d'écran GDI : on le dessine (comme sur Mac).
    private static void DrawCursor(Graphics g, Native.RECT r)
    {
        try
        {
            var ci = new Native.CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.CURSORINFO>() };
            if (!Native.GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == 0) return;
            int hx = 0, hy = 0;
            if (Native.GetIconInfo(ci.hCursor, out var ii))
            {
                hx = ii.xHotspot;
                hy = ii.yHotspot;
                if (ii.hbmMask != 0) Native.DeleteObject(ii.hbmMask);
                if (ii.hbmColor != 0) Native.DeleteObject(ii.hbmColor);
            }
            var hdc = g.GetHdc();
            try { Native.DrawIconEx(hdc, ci.ptScreenPos.X - r.Left - hx, ci.ptScreenPos.Y - r.Top - hy, ci.hCursor, 0, 0, 0, 0, 3); }
            finally { g.ReleaseHdc(hdc); }
        }
        catch { }
    }

    /// Taille à laquelle Claude traite l'image : on redimensionne nous-mêmes pour que les coordonnées
    /// renvoyées correspondent exactement à l'image envoyée.
    public static (int, int) FittedSize(int width, int height, int maxEdge = 2576, int maxTokens = 4784)
    {
        static int Ceil28(int v) => (v + 27) / 28;
        bool Fits(int w, int h) => Ceil28(w) * 28 <= maxEdge && Ceil28(h) * 28 <= maxEdge && Ceil28(w) * Ceil28(h) <= maxTokens;
        if (Fits(width, height)) return (width, height);
        if (height > width)
        {
            var (hh, ww) = FittedSize(height, width, maxEdge, maxTokens);
            return (ww, hh);
        }
        double aspect = (double)width / height;
        int HFor(int w) => Math.Max((int)Math.Round(w / aspect, MidpointRounding.ToEven), 1);
        int lo = 1, hi = width;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) / 2;
            if (Fits(mid, HFor(mid))) lo = mid; else hi = mid;
        }
        return (lo, HFor(lo));
    }

    public static byte[] EncodeJpeg(Image image, long quality)
    {
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        using var ms = new MemoryStream();
        image.Save(ms, codec, ps);
        return ms.ToArray();
    }

    /// Réencode une image pour qu'elle tienne en `maxBytes` (réduit la taille puis la qualité).
    public static byte[]? Shrink(byte[] image, int maxBytes)
    {
        try
        {
            using var src = Image.FromStream(new MemoryStream(image));
            int side = Math.Max(src.Width, src.Height);
            // Même taille d'abord (les coordonnées que renvoie le modèle restent justes), en baissant la qualité.
            for (double s = 1; s * side >= 320; s *= 0.8)
                foreach (var quality in new long[] { 70, 55, 40 })
                {
                    int w = Math.Max(1, (int)(src.Width * s)), h = Math.Max(1, (int)(src.Height * s));
                    using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src, new Rectangle(0, 0, w, h));
                    }
                    var jpeg = EncodeJpeg(bmp, quality);
                    if (jpeg.Length <= maxBytes) return jpeg;
                }
            return null;
        }
        catch { return null; }
    }

    /// Miniature JPEG (historique).
    public static byte[]? Thumbnail(byte[] jpeg, int maxPixel = 960)
    {
        try
        {
            using var src = Image.FromStream(new MemoryStream(jpeg));
            double s = Math.Min(1, maxPixel / (double)Math.Max(src.Width, src.Height));
            int w = Math.Max(1, (int)(src.Width * s)), h = Math.Max(1, (int)(src.Height * s));
            using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }
            return EncodeJpeg(bmp, 70);
        }
        catch { return null; }
    }
}
