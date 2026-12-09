using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
// Dans une fenêtre, « Theme » désigne la propriété StyledElement.Theme : on passe par cet alias.
using AppTheme = IntelligentCursor.Theme;
using Path = Avalonia.Controls.Shapes.Path;

namespace IntelligentCursor;

/// Petites animations des fenêtres flottantes (fondus, échelle) cadencées par Frames.
internal static class OverlayAnim
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Box> running = new();
    private sealed class Box { public Action? Step; }

    /// Anime `set(valeur)` de `from` à `to` en `ms`. Une nouvelle animation sur la même clé remplace la précédente.
    public static Task Run(object key, double from, double to, double ms, Action<double> set, Func<double, double>? ease = null)
    {
        Stop(key);
        var tcs = new TaskCompletionSource();
        long start = Environment.TickCount64;
        var box = running.GetOrCreateValue(key);
        void Step()
        {
            double t = ms <= 0 ? 1 : Math.Min(1, (Environment.TickCount64 - start) / ms);
            double k = ease?.Invoke(t) ?? t;
            set(from + (to - from) * k);
            if (t >= 1)
            {
                Frames.Remove(Step);
                if (box.Step == Step) box.Step = null;
                tcs.TrySetResult();
            }
        }
        box.Step = Step;
        set(from);
        Frames.Add(Step);
        return tcs.Task;
    }

    /// Arrête l'animation en cours sur cette clé (la valeur reste où elle est).
    public static void Stop(object key)
    {
        if (running.TryGetValue(key, out var box) && box.Step is { } s)
        {
            Frames.Remove(s);
            box.Step = null;
        }
    }

    /// Animation qui se répète (aller-retour), jusqu'à Stop(key).
    public static void Pulse(object key, double from, double to, double halfPeriodMs, Action<double> set)
    {
        Stop(key);
        long start = Environment.TickCount64;
        var box = running.GetOrCreateValue(key);
        void Step()
        {
            double phase = (Environment.TickCount64 - start) / halfPeriodMs;
            // Va-et-vient sinusoïdal (SineEase in-out, auto-reverse).
            double k = (1 - Math.Cos(phase * Math.PI)) / 2;
            set(from + (to - from) * k);
        }
        box.Step = Step;
        set(from);
        Frames.Add(Step);
    }

    public static double EaseOutQuad(double t) => 1 - (1 - t) * (1 - t);

    public static Task FadeIn(Window w, double ms = 150) => Run(w, w.Opacity >= 1 ? 0 : w.Opacity, 1, ms, v => w.Opacity = v);
    public static Task FadeOut(Window w, double ms = 250) => Run(w, w.Opacity, 0, ms, v => w.Opacity = v);

    /// Taille du contenu (unités d'interface) avant que la fenêtre ne l'ait mise en page.
    public static Size Measure(Window w)
    {
        if (w.Content is not Control c) return default;
        c.Measure(Size.Infinity);
        return c.DesiredSize;
    }
}

/// Verre des petits panneaux flottants (toast, réponse au survol). Sous Linux, pas de flou de ce qu'il y a
/// dessous : un fond plus ou moins présent selon le niveau. -1 hors mode discret, sinon DiscreetVisibility (0–3).
internal static class OverlayGlass
{
    public static void Apply(SmoothBorder b, int level)
    {
        var baseColor = AppTheme.Dark ? Color.FromRgb(0x26, 0x26, 0x2C) : Color.FromRgb(0xFA, 0xFA, 0xFC);
        switch (level)
        {
            case 0:
                b.Background = Brushes.Transparent;
                b.BorderBrush = Brushes.Transparent;
                break;
            case 1:
                b.Background = AppTheme.Frozen(AppTheme.WithAlpha(baseColor, 0.35));
                b.BorderBrush = Brushes.Transparent;
                break;
            case 2:
                b.Background = AppTheme.Frozen(AppTheme.WithAlpha(baseColor, 0.62));
                b.BorderBrush = AppTheme.Fill(0.06);
                break;
            default:
                b.Background = AppTheme.GlassFill;
                b.BorderBrush = AppTheme.GlassStroke;
                break;
        }
    }
}

// MARK: - Pointeur compagnon

/// Flèche lumineuse qui vole jusqu'aux éléments que Claude veut montrer.
internal sealed class PointerController
{
    private readonly PointerWindow window = new();
    private readonly Queue<(int X, int Y, string Label)> queue = new();
    private bool busy;
    private int generation;

    public void Enqueue(int x, int y, string label)
    {
        queue.Enqueue((x, y, label));
        if (!busy) Next();
    }

    public void Hide()
    {
        generation++;
        queue.Clear();
        busy = false;
        window.Stop();
        if (window.IsVisible) window.Hide();
    }

    private async void Next()
    {
        if (queue.Count == 0) { busy = false; return; }
        busy = true;
        var (x, y, label) = queue.Dequeue();
        int gen = generation;
        bool first = !window.IsVisible;
        window.EnsureShown();
        window.SetLabel("");
        await window.FlyTo(x, y, first);
        if (gen != generation) return;
        window.SetLabel(label);
        window.Ring();
        await Task.Delay(1800);
        if (gen != generation) return;
        Next();
    }
}

internal sealed class PointerWindow : FloatingWindow
{
    private const double Tip = 14;
    private readonly SmoothBorder labelBox;
    private readonly TextBlock label;
    private readonly Ellipse ring;
    private readonly ScaleTransform labelScale = new(1, 1);
    private Action? flight;

    public PointerWindow()
    {
        Width = 320;
        Height = 90;
        var canvas = new Canvas();

        ring = new Ellipse { Width = 10, Height = 10, Stroke = AppTheme.AccentBrush, StrokeThickness = 2, Opacity = 0 };
        Canvas.SetLeft(ring, Tip - 5);
        Canvas.SetTop(ring, Tip - 5);
        canvas.Children.Add(ring);

        // Forme de flèche de souris, pointe en (0,0), 22×28.
        double w = 22, h = 28;
        var geo = Geometry.Parse(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"M0,0 L0,{h * 0.86} L{w * 0.30},{h * 0.64} L{w * 0.50},{h} L{w * 0.68},{h * 0.92} L{w * 0.48},{h * 0.57} L{w * 0.95},{h * 0.57} Z"));
        var arrow = new Path
        {
            Data = geo,
            Fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(AppTheme.Aurora[0], 0), new GradientStop(AppTheme.Aurora[1], 0.5), new GradientStop(AppTheme.Aurora[2], 1) },
            },
            Stroke = Brushes.White,
            StrokeThickness = 1.6,
            StrokeJoin = PenLineJoin.Round,
            Effect = new DropShadowEffect { Color = AppTheme.Aurora[1], BlurRadius = 16, OffsetX = 0, OffsetY = 0, Opacity = 0.8 },
        };
        Canvas.SetLeft(arrow, Tip);
        Canvas.SetTop(arrow, Tip);
        canvas.Children.Add(arrow);

        label = AppTheme.Text("", 12.5, FontWeight.SemiBold);
        labelBox = AppTheme.Glass(label, 14, padding: new Thickness(11, 6, 11, 6));
        labelBox.RenderTransform = labelScale;
        labelBox.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
        labelBox.IsVisible = false;
        Canvas.SetLeft(labelBox, 38);
        Canvas.SetTop(labelBox, 38);
        canvas.Children.Add(labelBox);
        Content = canvas;
    }

    public void SetLabel(string text)
    {
        label.Text = text;
        bool show = text.Length > 0;
        labelBox.IsVisible = show;
        if (!show) return;
        var back = new BackEaseOut();
        OverlayAnim.Run(labelScale, 0.5, 1, 320, v => labelScale.ScaleX = labelScale.ScaleY = v, t => back.Ease(t));
        OverlayAnim.Run(labelBox, 0, 1, 200, v => labelBox.Opacity = v);
    }

    /// Onde à l'arrivée.
    public void Ring()
    {
        OverlayAnim.Run(ring, 0, 1, 900, k =>
        {
            double e = OverlayAnim.EaseOutQuad(k);
            double size = 10 + (56 - 10) * e;
            ring.Width = ring.Height = size;
            double pos = (Tip - 5) + ((Tip - 28) - (Tip - 5)) * e;
            Canvas.SetLeft(ring, pos);
            Canvas.SetTop(ring, pos);
            ring.Opacity = 1 - k;
        });
    }

    public void Stop()
    {
        if (flight != null) Frames.Remove(flight);
        flight = null;
    }

    /// Vol jusqu'au point (pixels écran), courbe « ease-out » (0.2, 0.85, 0.25, 1) en 0,75 s.
    public Task FlyTo(int x, int y, bool fromCursor)
    {
        Stop();
        var tcs = new TaskCompletionSource();
        double s = Scale;
        int tx = (int)Math.Round(x - Tip * s), ty = (int)Math.Round(y - Tip * s);
        int sx, sy;
        if (fromCursor)
        {
            var c = Native.Cursor;
            sx = (int)Math.Round(c.X - Tip * s);
            sy = (int)Math.Round(c.Y - Tip * s);
            MoveTo(sx, sy);
            Opacity = 0;
        }
        else
        {
            sx = Position.X;
            sy = Position.Y;
        }
        long start = Environment.TickCount64;
        const double duration = 750;
        Action? step = null;
        step = () =>
        {
            double t = Math.Min(1, (Environment.TickCount64 - start) / duration);
            double k = Bezier(t, 0.2, 0.85, 0.25, 1.0);
            Position = new PixelPoint((int)Math.Round(sx + (tx - sx) * k), (int)Math.Round(sy + (ty - sy) * k));
            if (Opacity < 1) Opacity = Math.Min(1, t * 3);
            if (t >= 1)
            {
                Stop();
                Raise();
                tcs.TrySetResult();
            }
        };
        flight = step;
        Frames.Add(step);
        return tcs.Task;
    }

    /// Courbe de Bézier cubique (comme CAMediaTimingFunction) : y pour un x donné.
    private static double Bezier(double x, double x1, double y1, double x2, double y2)
    {
        double t = x;
        for (int i = 0; i < 8; i++)
        {
            double cx = 3 * x1 * t * (1 - t) * (1 - t) + 3 * x2 * t * t * (1 - t) + t * t * t - x;
            double dx = 3 * x1 * (1 - t) * (1 - 3 * t) + 3 * x2 * t * (2 - 3 * t) + 3 * t * t;
            if (Math.Abs(dx) < 1e-6) break;
            t = Math.Clamp(t - cx / dx, 0, 1);
        }
        return 3 * y1 * t * (1 - t) * (1 - t) + 3 * y2 * t * t * (1 - t) + t * t * t;
    }
}

// MARK: - Toast

/// Petit message éphémère près du curseur (ex. « Humanize activé »), sans prendre le clavier ni la souris.
internal static class Toast
{
    private static ToastWindow? window;
    private static int generation;

    public static async void Show(string text, string symbol, int milliseconds = 1300)
    {
        window ??= new ToastWindow();
        int gen = ++generation;
        window.Set(text, symbol);
        OverlayAnim.Stop(window);
        window.Opacity = 0;
        window.ApplyGlass();
        window.EnsureShown();
        window.PlaceNearCursor();
        _ = OverlayAnim.Run(window, 0, 1, 150, v => window.Opacity = v);
        await Task.Delay(milliseconds);
        if (gen != generation) return;
        await OverlayAnim.Run(window, window.Opacity, 0, 250, v => window.Opacity = v);
        if (gen == generation) window.Hide();
    }

    private sealed class ToastWindow : FloatingWindow
    {
        private readonly TextBlock glyph = AppTheme.Glyph("", 12.5, AppTheme.PrimaryBrush);
        private readonly TextBlock text = AppTheme.Text("", 12.5, FontWeight.SemiBold, wrap: true);
        private readonly SmoothBorder pill;

        public ToastWindow()
        {
            SizeToContent = SizeToContent.WidthAndHeight;
            text.MaxWidth = 340;
            pill = AppTheme.Glass(AppTheme.Row(7, glyph, text), 100, shadow: true, padding: new Thickness(13, 8, 13, 8));
            Content = new Border { Padding = new Thickness(10), Child = pill };
        }

        /// Verre comme la bulle (plus léger en mode discret).
        public void ApplyGlass()
        {
            // Les messages restent un minimum visibles, même en mode discret invisible.
            OverlayGlass.Apply(pill, Prefs.Discreet ? Math.Max(1, Prefs.DiscreetVisibility) : -1);
            if (Prefs.Discreet) pill.SetShadow(0); else pill.SetShadow(0.16, 30, 8);
        }

        public void Set(string t, string symbol)
        {
            text.Text = t;
            glyph.Text = symbol;
            // Texte long sur plusieurs lignes : coins arrondis plutôt qu'une pilule.
            pill.CornerRadius = new CornerRadius(t.Length > 48 ? 14 : 100);
        }

        public void PlaceNearCursor()
        {
            var c = Native.Cursor;
            MoveTo(c.X + (int)(10 * Scale), c.Y + (int)(10 * Scale));
        }
    }
}
