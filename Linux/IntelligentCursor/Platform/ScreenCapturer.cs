using System.Diagnostics;
using SkiaSharp;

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

/// Capture de l'écran :
///  • session X11 : lecture directe des pixels (XGetImage), rapide ;
///  • Wayland : portail du bureau (GNOME, KDE…, autorisation demandée une fois), sinon grim, spectacle ou gnome-screenshot.
/// Les fenêtres de l'app sont masquées le temps de la capture (CaptureGuard).
internal static class ScreenCapturer
{
    public static Task<CapturedFrame> CaptureAsync(ScreenTarget target) =>
        CaptureGuard.RunAsync(target.Bounds, () => CaptureCore(target));

    /// Version bloquante (à appeler hors du thread de l'interface).
    public static CapturedFrame Capture(ScreenTarget target) => CaptureAsync(target).GetAwaiter().GetResult();

    private static async Task<CapturedFrame> CaptureCore(ScreenTarget target)
    {
        var r = target.Bounds;
        using var raw = await Grab(r);
        return Finish(raw, r);
    }

    /// Méthode utilisée (affichée dans Réglages › Autorisations).
    public static string? Method
    {
        get
        {
            if (!Os.IsWayland && X11.Available) return "X11";
            if (portal != false) return "Portail du bureau";
            foreach (var t in new[] { "grim", "spectacle", "gnome-screenshot" }) if (Tools.Has(t)) return t;
            return null;
        }
    }

    private static bool? portal;

    /// Pixels bruts de l'écran `r`.
    private static async Task<SKBitmap> Grab(Native.RECT r)
    {
        if (!Os.IsWayland && X11.CaptureRoot(r.Left, r.Top, r.Width, r.Height) is { } px)
        {
            var bmp = new SKBitmap(new SKImageInfo(px.Width, px.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            System.Runtime.InteropServices.Marshal.Copy(px.Bgra, 0, bmp.GetPixels(), px.Bgra.Length);
            DrawCursor(bmp, r);
            return bmp;
        }

        // Wayland : capture de tout le bureau dans un fichier, puis découpe de l'écran voulu.
        string? file = null;
        Exception? last = null;
        if (portal != false)
        {
            try { file = await DBus.PortalScreenshot(); portal = true; }
            catch (Exception e) { last = e; if (portal == null) portal = false; Log.Info($"Portail de capture : {e.Message}"); }
        }
        file ??= await CaptureWithTool();
        if (file == null) throw new InvalidOperationException($"Aucune méthode de capture d'écran disponible ({last?.Message ?? "installe grim ou le portail du bureau"}).");
        try
        {
            using var full = SKBitmap.Decode(file) ?? throw new InvalidOperationException("capture illisible");
            var all = X11.Screens();
            int minX = all.Min(s => s.Left), minY = all.Min(s => s.Top);
            int vw = all.Max(s => s.Right) - minX, vh = all.Max(s => s.Bottom) - minY;
            double kx = full.Width / (double)Math.Max(1, vw), ky = full.Height / (double)Math.Max(1, vh);
            var src = SKRectI.Create((int)Math.Round((r.Left - minX) * kx), (int)Math.Round((r.Top - minY) * ky),
                                     (int)Math.Round(r.Width * kx), (int)Math.Round(r.Height * ky));
            src.Intersect(new SKRectI(0, 0, full.Width, full.Height));
            var crop = new SKBitmap(new SKImageInfo(r.Width, r.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(crop))
            using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
                canvas.DrawBitmap(full, src, new SKRect(0, 0, r.Width, r.Height), paint);
            DrawCursor(crop, r);
            return crop;
        }
        finally { try { File.Delete(file); } catch { } }
    }

    private static async Task<string?> CaptureWithTool()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ic-capture-{Guid.NewGuid():N}.png");
        (string Tool, string[] Args)[] tools =
        [
            ("grim", [path]),
            ("spectacle", ["-b", "-n", "-f", "-o", path]),
            ("gnome-screenshot", ["-f", path]),
        ];
        foreach (var (tool, args) in tools)
        {
            if (!Tools.Has(tool)) continue;
            var (code, _) = await Tools.Run(tool, args, 15);
            if (code == 0 && File.Exists(path)) return path;
        }
        return null;
    }

    /// Le curseur n'apparaît pas dans la capture : on dessine une flèche à sa place (comme sur Windows et Mac).
    private static void DrawCursor(SKBitmap bmp, Native.RECT r)
    {
        var p = Native.Cursor;
        if (!r.Contains(p.X, p.Y)) return;
        float s = (float)Math.Max(1, Native.MonitorAt(p.X, p.Y).scale);
        float x = p.X - r.Left, y = p.Y - r.Top;
        using var path = new SKPath();
        path.MoveTo(x, y);
        path.LineTo(x, y + 17 * s);
        path.LineTo(x + 4.5f * s, y + 13 * s);
        path.LineTo(x + 7.5f * s, y + 19.5f * s);
        path.LineTo(x + 10 * s, y + 18.5f * s);
        path.LineTo(x + 7 * s, y + 12 * s);
        path.LineTo(x + 12.5f * s, y + 12 * s);
        path.Close();
        using var canvas = new SKCanvas(bmp);
        using var fill = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Fill };
        using var stroke = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f * s };
        canvas.DrawPath(path, fill);
        canvas.DrawPath(path, stroke);
    }

    private static CapturedFrame Finish(SKBitmap raw, Native.RECT r)
    {
        var (w, h) = FittedSize(raw.Width, raw.Height);
        SKBitmap image = raw;
        SKBitmap? resized = null;
        if (w != raw.Width || h != raw.Height)
        {
            resized = raw.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), SKFilterQuality.High);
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
        finally { resized?.Dispose(); }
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

    public static byte[] EncodeJpeg(SKBitmap image, int quality)
    {
        using var img = SKImage.FromBitmap(image);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }

    /// Réencode une image pour qu'elle tienne en `maxBytes` (réduit la taille puis la qualité).
    public static byte[]? Shrink(byte[] image, int maxBytes)
    {
        try
        {
            using var src = SKBitmap.Decode(image);
            if (src == null) return null;
            int side = Math.Max(src.Width, src.Height);
            // Même taille d'abord (les coordonnées que renvoie le modèle restent justes), en baissant la qualité.
            for (double s = 1; s * side >= 320; s *= 0.8)
                foreach (var quality in new[] { 70, 55, 40 })
                {
                    int w = Math.Max(1, (int)(src.Width * s)), h = Math.Max(1, (int)(src.Height * s));
                    using var bmp = src.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), SKFilterQuality.High);
                    if (bmp == null) return null;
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
            using var src = SKBitmap.Decode(jpeg);
            if (src == null) return null;
            double s = Math.Min(1, maxPixel / (double)Math.Max(src.Width, src.Height));
            int w = Math.Max(1, (int)(src.Width * s)), h = Math.Max(1, (int)(src.Height * s));
            using var bmp = src.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), SKFilterQuality.High);
            return EncodeJpeg(bmp, 70);
        }
        catch { return null; }
    }
}

/// Petits outils en ligne de commande (présence, exécution).
internal static class Tools
{
    private static readonly Dictionary<string, bool> cache = new();

    public static bool Has(string tool)
    {
        lock (cache)
        {
            if (cache.TryGetValue(tool, out var b)) return b;
            var path = Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin";
            b = path.Split(':').Any(d => d.Length > 0 && File.Exists(Path.Combine(d, tool)));
            cache[tool] = b;
            return b;
        }
    }

    public static string? First(params string[] tools) => tools.FirstOrDefault(Has);

    /// Lance un outil, attend sa fin (au plus `timeoutSeconds`), renvoie le code et la sortie standard.
    public static async Task<(int Code, string Output)> Run(string tool, IEnumerable<string> args, int timeoutSeconds = 10, string? stdin = null)
    {
        try
        {
            var psi = new ProcessStartInfo(tool)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin != null,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            if (stdin != null) { await p.StandardInput.WriteAsync(stdin); p.StandardInput.Close(); }
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, ""); }
            return (p.ExitCode, await output);
        }
        catch (Exception e) { Log.Info($"{tool} : {e.Message}"); return (-1, ""); }
    }
}
