using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace IntelligentCursor;

/// Fenêtre flottante transparente, au-dessus de tout, jamais activée, ignorée par la souris et invisible des captures.
internal class FloatingWindow : Window
{
    protected nint Hwnd;
    /// Invisible des captures d'écran (Windows 10 2004 ou plus récent).
    protected bool ExcludedFromCapture;

    public FloatingWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Left = -10000;
        Top = -10000;
        IsHitTestVisible = false;
        FontFamily = Theme.Font;
        SourceInitialized += (_, _) =>
        {
            Hwnd = new WindowInteropHelper(this).Handle;
            Native.SetExStyle(Hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT, Native.WS_EX_APPWINDOW);
            ExcludedFromCapture = Native.SetWindowDisplayAffinity(Hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        };
    }

    protected double Scale => Hwnd != 0 ? Native.GetDpiForWindow(Hwnd) / 96.0 : 1;

    protected void MoveTo(int x, int y) =>
        Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

    protected Native.RECT Rect
    {
        get { Native.GetWindowRect(Hwnd, out var r); return r; }
    }

    public void EnsureShown()
    {
        if (!IsVisible) Show();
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
    private readonly Border labelBox;
    private readonly TextBlock label;
    private readonly Ellipse ring;
    private readonly ScaleTransform labelScale = new(1, 1);
    private EventHandler? flight;

    public PointerWindow()
    {
        Width = 320;
        Height = 90;
        var canvas = new Canvas();

        ring = new Ellipse { Width = 10, Height = 10, Stroke = Theme.AccentBrush, StrokeThickness = 2, Opacity = 0 };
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
            Fill = new LinearGradientBrush(new GradientStopCollection
            {
                new(Theme.Aurora[0], 0), new(Theme.Aurora[1], 0.5), new(Theme.Aurora[2], 1),
            }, new Point(0, 0), new Point(1, 1)),
            Stroke = Brushes.White,
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round,
            Effect = new DropShadowEffect { Color = Theme.Aurora[1], BlurRadius = 16, ShadowDepth = 0, Opacity = 0.8 },
        };
        Canvas.SetLeft(arrow, Tip);
        Canvas.SetTop(arrow, Tip);
        canvas.Children.Add(arrow);

        label = Theme.Text("", 12.5, FontWeights.SemiBold);
        labelBox = Theme.Glass(label, 14, padding: new Thickness(11, 6, 11, 6));
        labelBox.RenderTransform = labelScale;
        labelBox.RenderTransformOrigin = new Point(0, 0);
        labelBox.Visibility = Visibility.Collapsed;
        Canvas.SetLeft(labelBox, 38);
        Canvas.SetTop(labelBox, 38);
        canvas.Children.Add(labelBox);
        Content = canvas;
    }

    public void SetLabel(string text)
    {
        label.Text = text;
        bool show = text.Length > 0;
        labelBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var ease = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut };
        labelScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        labelScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        labelBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
    }

    /// Onde à l'arrivée.
    public void Ring()
    {
        var d = TimeSpan.FromMilliseconds(900);
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var size = new DoubleAnimation(10, 56, d) { EasingFunction = ease };
        ring.BeginAnimation(WidthProperty, size);
        ring.BeginAnimation(HeightProperty, size);
        var pos = new DoubleAnimation(Tip - 5, Tip - 28, d) { EasingFunction = ease };
        ring.BeginAnimation(Canvas.LeftProperty, pos);
        ring.BeginAnimation(Canvas.TopProperty, pos);
        ring.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, d));
    }

    public void Stop()
    {
        if (flight != null) CompositionTarget.Rendering -= flight;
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
            var r = Rect;
            sx = r.Left;
            sy = r.Top;
        }
        long start = Environment.TickCount64;
        const double duration = 750;
        flight = (_, _) =>
        {
            double t = Math.Min(1, (Environment.TickCount64 - start) / duration);
            double k = Bezier(t, 0.2, 0.85, 0.25, 1.0);
            MoveTo((int)Math.Round(sx + (tx - sx) * k), (int)Math.Round(sy + (ty - sy) * k));
            if (Opacity < 1) Opacity = Math.Min(1, t * 3);
            if (t >= 1)
            {
                Stop();
                tcs.TrySetResult();
            }
        };
        CompositionTarget.Rendering += flight;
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
        window.BeginAnimation(UIElement.OpacityProperty, null);
        window.Opacity = 0;
        window.EnsureShown();
        window.PlaceNearCursor();
        window.CaptureGlass();
        window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        await Task.Delay(milliseconds);
        if (gen != generation) return;
        window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)));
        await Task.Delay(260);
        if (gen == generation) window.Hide();
    }

    private sealed class ToastWindow : FloatingWindow
    {
        private readonly TextBlock glyph = Theme.Glyph("", 12.5, Theme.PrimaryBrush);
        private readonly TextBlock text = Theme.Text("", 12.5, FontWeights.SemiBold, wrap: true);
        private readonly SmoothBorder pill;
        private readonly LiveGlass glass;

        public ToastWindow()
        {
            SizeToContent = SizeToContent.WidthAndHeight;
            text.MaxWidth = 340;
            pill = Theme.Glass(Theme.Row(7, glyph, text), 100, shadow: true, padding: new Thickness(13, 8, 13, 8));
            Content = new Border { Padding = new Thickness(10), Child = pill };
            glass = new LiveGlass(this, () => [pill]);
        }

        /// Verre comme la bulle : ce qu'il y a dessous, flouté (clair en mode discret).
        public void CaptureGlass()
        {
            glass.Attach(Hwnd, ExcludedFromCapture);
            // Les messages restent un minimum visibles, même en mode discret invisible.
            glass.Level = Prefs.Discreet ? Math.Max(1, Prefs.DiscreetVisibility) : -1;
            if (Prefs.Discreet) pill.SetShadow(0); else pill.SetShadow(0.16, 30, 8);
            glass.CaptureNow();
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
            UpdateLayout();
            var c = Native.Cursor;
            MoveTo(c.X + (int)(10 * Scale), c.Y + (int)(10 * Scale));
        }
    }
}
