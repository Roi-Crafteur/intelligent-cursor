using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace IntelligentCursor;

/// Pile horizontale ou verticale avec espacement entre les enfants visibles (comme HStack / VStack).
internal class Stack : Panel
{
    public Orientation Orientation { get; set; }
    public double Spacing { get; set; }
    /// Alignement transversal des enfants.
    public HorizontalAlignment ItemsH { get; set; } = HorizontalAlignment.Stretch;

    public Stack() { }

    public Stack(Orientation o, double spacing, params UIElement[] children)
    {
        Orientation = o;
        Spacing = spacing;
        foreach (var c in children) Children.Add(c);
    }

    private IEnumerable<UIElement> Visible => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed);

    protected override Size MeasureOverride(Size available)
    {
        double main = 0, cross = 0;
        int n = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (Orientation == Orientation.Horizontal) c.Measure(new Size(double.PositiveInfinity, available.Height));
            else c.Measure(new Size(available.Width, double.PositiveInfinity));
            if (c.Visibility == Visibility.Collapsed) continue;
            var d = c.DesiredSize;
            if (Orientation == Orientation.Horizontal) { main += d.Width; cross = Math.Max(cross, d.Height); }
            else { main += d.Height; cross = Math.Max(cross, d.Width); }
            n++;
        }
        if (n > 1) main += Spacing * (n - 1);
        return Orientation == Orientation.Horizontal ? new Size(main, cross) : new Size(cross, main);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double pos = 0;
        foreach (var c in Visible)
        {
            var d = c.DesiredSize;
            if (Orientation == Orientation.Horizontal)
            {
                double h = c is FrameworkElement { VerticalAlignment: VerticalAlignment.Stretch } ? final.Height : d.Height;
                double y = c is FrameworkElement fe ? fe.VerticalAlignment switch
                {
                    VerticalAlignment.Top => 0,
                    VerticalAlignment.Bottom => final.Height - h,
                    VerticalAlignment.Center => (final.Height - h) / 2,
                    _ => 0,
                } : 0;
                c.Arrange(new Rect(pos, y, d.Width, h));
                pos += d.Width + Spacing;
            }
            else
            {
                var align = c is FrameworkElement fe ? fe.HorizontalAlignment : HorizontalAlignment.Stretch;
                if (align == HorizontalAlignment.Stretch && ItemsH != HorizontalAlignment.Stretch) align = ItemsH;
                double w = align == HorizontalAlignment.Stretch ? final.Width : Math.Min(d.Width, final.Width);
                double x = align switch
                {
                    HorizontalAlignment.Right => final.Width - w,
                    HorizontalAlignment.Center => (final.Width - w) / 2,
                    _ => 0,
                };
                c.Arrange(new Rect(x, pos, w, d.Height));
                pos += d.Height + Spacing;
            }
        }
        return final;
    }
}

/// L'orbe animé : il respire au repos, pulse avec la voix, tourne vite quand il réfléchit.
internal sealed class Orb : Grid
{
    public double Speed = 0.25;      // tours par seconde
    public double Level;             // 0…1, niveau du micro
    private readonly RotateTransform haloSpin = new(0, 0.5, 0.5), coreSpin = new(0, 0.5, 0.5);
    private readonly ScaleTransform haloScale = new(1, 1), coreScale = new(1, 1);
    private readonly double size;
    private static BitmapSource? conic;

    public Orb(double size = 26)
    {
        this.size = size;
        Width = Height = size;
        IsHitTestVisible = false;
        var halo = new Ellipse
        {
            Fill = new ImageBrush(Conic()) { RelativeTransform = haloSpin },
            Effect = new BlurEffect { Radius = size * 0.32, RenderingBias = RenderingBias.Performance },
            Opacity = 0.9,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = haloScale,
        };
        var core = new Grid { RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = coreScale };
        core.Children.Add(new Ellipse { Fill = new ImageBrush(Conic()) { RelativeTransform = coreSpin } });
        var highlight = new RadialGradientBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF), Color.FromArgb(0, 0xFF, 0xFF, 0xFF))
        {
            GradientOrigin = new Point(0.38, 0.32),
            Center = new Point(0.38, 0.32),
            RadiusX = 0.45,
            RadiusY = 0.45,
        };
        core.Children.Add(new Ellipse { Fill = highlight });
        core.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)), StrokeThickness = 0.8 });
        Children.Add(halo);
        Children.Add(core);
        Loaded += (_, _) => CompositionTarget.Rendering += Tick;
        Unloaded += (_, _) => CompositionTarget.Rendering -= Tick;
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        double t = Environment.TickCount64 / 1000.0;
        double angle = (t * Speed * 360) % 360;
        double breathe = 1 + 0.05 * Math.Sin(t * 2.2) + Level * 0.35;
        haloSpin.Angle = angle;
        coreSpin.Angle = -angle;
        haloScale.ScaleX = haloScale.ScaleY = breathe * 1.15;
        coreScale.ScaleX = coreScale.ScaleY = breathe;
    }

    /// Dégradé conique (WPF n'en a pas) : une petite image calculée une seule fois.
    private static BitmapSource Conic()
    {
        if (conic != null) return conic;
        const int n = 96;
        var px = new byte[n * n * 4];
        var cols = Theme.Aurora;
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            double a = Math.Atan2(y - n / 2.0 + 0.5, x - n / 2.0 + 0.5) / (2 * Math.PI);
            if (a < 0) a += 1;
            double f = a * (cols.Length - 1);
            int i = Math.Min((int)f, cols.Length - 2);
            double k = f - i;
            var c0 = cols[i];
            var c1 = cols[i + 1];
            int o = (y * n + x) * 4;
            px[o] = (byte)(c0.B + (c1.B - c0.B) * k);
            px[o + 1] = (byte)(c0.G + (c1.G - c0.G) * k);
            px[o + 2] = (byte)(c0.R + (c1.R - c0.R) * k);
            px[o + 3] = 255;
        }
        var bmp = BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgra32, null, px, n * 4);
        bmp.Freeze();
        return conic = bmp;
    }
}

/// Barres de niveau sonore pendant l'écoute.
internal sealed class Waveform : StackPanel
{
    private readonly Rectangle[] bars;

    public Waveform(int count)
    {
        Orientation = Orientation.Horizontal;
        Height = 24;
        VerticalAlignment = VerticalAlignment.Center;
        var fill = new LinearGradientBrush(Theme.Aurora[0], Theme.Aurora[2], new Point(0, 1), new Point(0, 0));
        fill.Freeze();
        bars = Enumerable.Range(0, count).Select(i => new Rectangle
        {
            Width = 3,
            Height = 4,
            RadiusX = 1.5,
            RadiusY = 1.5,
            Fill = fill,
            Margin = new Thickness(i == 0 ? 0 : 2.5, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        }).ToArray();
        foreach (var b in bars) Children.Add(b);
    }

    public void Update(double[] levels)
    {
        int offset = Math.Max(0, levels.Length - bars.Length);
        for (int i = 0; i < bars.Length; i++)
        {
            double l = offset + i < levels.Length ? levels[offset + i] : 0;
            bars[i].Height = 4 + l * 20;
        }
    }
}

/// Texte « en train de réfléchir » avec un reflet qui défile.
internal sealed class ShimmerText : ContentControl
{
    private readonly TextBlock text;
    private readonly TranslateTransform shift = new();

    public ShimmerText(double size = 13.5)
    {
        text = Theme.Text("", size, FontWeights.Medium);
        var sec = ((SolidColorBrush)Theme.SecondaryBrush).Color;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            RelativeTransform = shift,
            GradientStops =
            {
                new GradientStop(sec, 0), new GradientStop(sec, 0.35),
                new GradientStop(Theme.Dark ? Colors.White : Color.FromRgb(0xFF, 0xFF, 0xFF), 0.5),
                new GradientStop(sec, 0.65), new GradientStop(sec, 1),
            },
        };
        if (!Theme.Dark) brush.GradientStops[2].Color = Theme.WithAlpha(Theme.Primary, 0.18);
        text.Foreground = brush;
        Content = text;
        Loaded += (_, _) => CompositionTarget.Rendering += Tick;
        Unloaded += (_, _) => CompositionTarget.Rendering -= Tick;
    }

    public string Text { get => text.Text; set => text.Text = value; }

    private void Tick(object? s, EventArgs e)
    {
        if (!IsVisible) return;
        double phase = (Environment.TickCount64 / 1000.0 * 0.7) % 1;
        shift.X = phase * 2 - 1;
    }
}

/// Petite roue de chargement.
internal sealed class Spinner : Grid
{
    public Spinner(double size = 16)
    {
        Width = Height = size;
        var rot = new RotateTransform(0, size / 2, size / 2);
        var arc = new Path
        {
            Stroke = Theme.SecondaryBrush,
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse($"M {size / 2},1 A {size / 2 - 1},{size / 2 - 1} 0 1 1 1,{size / 2}"),
            RenderTransform = rot,
        };
        Children.Add(arc);
        rot.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
    }
}

/// Bouton rond discret avec un glyphe (copier, fermer…).
internal sealed class IconButton : SmoothBorder
{
    private readonly TextBlock glyph;
    public Action? Click;

    public IconButton(string symbol, string help, Action click, double size = 24)
    {
        Click = click;
        Width = Height = size;
        CornerRadius = new CornerRadius(size / 2);
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        ToolTip = help;
        glyph = Theme.Glyph(symbol, 11);
        Child = glyph;
        MouseEnter += (_, _) => Background = Theme.Fill(0.12);
        MouseLeave += (_, _) => Background = Brushes.Transparent;
        MouseLeftButtonUp += (_, e) => { e.Handled = true; Click?.Invoke(); };
    }

    public string Symbol { get => glyph.Text; set => glyph.Text = value; }
    public void SetHelp(string help) => ToolTip = help;
    public void SetColor(Brush b) => glyph.Foreground = b;
}

/// Bouton capsule générique (contenu libre), avec survol.
internal class PillButton : SmoothBorder
{
    public Action? Click;
    private Brush normal;
    private readonly Brush hover;
    /// Survol en voile par-dessus le fond (boutons en verre, dont le fond est géré ailleurs).
    public bool HoverAsOverlay { get; set; }

    public PillButton(UIElement content, Action click, Brush? background = null, Brush? hoverBackground = null, Thickness? padding = null)
    {
        Click = click;
        Child = content;
        normal = background ?? Brushes.Transparent;
        hover = hoverBackground ?? Theme.Fill(0.1);
        Background = normal;
        CornerRadius = new CornerRadius(100);
        Padding = padding ?? new Thickness(11, 6, 11, 6);
        Cursor = Cursors.Hand;
        MouseEnter += (_, _) => { if (HoverAsOverlay) Overlay = hover; else Background = hover; };
        MouseLeave += (_, _) => { if (HoverAsOverlay) Overlay = null; else Background = normal; };
        MouseLeftButtonUp += (_, e) => { e.Handled = true; Click?.Invoke(); };
    }

    public void SetNormal(Brush b)
    {
        normal = b;
        if (!IsMouseOver) Background = b;
    }
}

/// Touche de clavier dessinée (« Ctrl droit », « C »…).
internal sealed class Keycap : SmoothBorder
{
    public Keycap(string text, bool small = false)
    {
        Child = new TextBlock
        {
            Text = text,
            FontFamily = Theme.Font,
            FontSize = small ? 11.5 : 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.PrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Padding = new Thickness(small ? 6 : 9, 0, small ? 6 : 9, 0);
        MinWidth = small ? 22 : 28;
        Height = small ? 20 : 26;
        CornerRadius = new CornerRadius(small ? 5 : 7);
        Background = Theme.Frozen(Theme.Dark ? Color.FromRgb(0x3A, 0x3A, 0x40) : Colors.White);
        BorderBrush = Theme.Fill(0.14);
        BorderThickness = new Thickness(0.6);
        SetShadow(0.12, 2, 1);
        Margin = new Thickness(0, 0, 4, 0);
    }
}

/// Interrupteur (style iOS / Windows 11).
internal sealed class Switch : SmoothBorder
{
    private readonly Ellipse knob;
    private readonly TranslateTransform move = new();
    private bool isOn;
    public event Action<bool>? Toggled;

    public Switch(bool on)
    {
        Width = 40;
        Height = 22;
        CornerRadius = new CornerRadius(11);
        Cursor = Cursors.Hand;
        knob = new Ellipse
        {
            Width = 16,
            Height = 16,
            Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(3, 0, 0, 0),
            RenderTransform = move,
            Effect = new DropShadowEffect { Opacity = 0.25, BlurRadius = 3, ShadowDepth = 1, Direction = 270 },
        };
        Child = knob;
        VerticalAlignment = VerticalAlignment.Center;
        Set(on, false);
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Set(!isOn, true);
            Toggled?.Invoke(isOn);
        };
    }

    public bool IsOn { get => isOn; set => Set(value, true); }

    private void Set(bool on, bool animate)
    {
        isOn = on;
        Background = on ? Theme.AccentBrush : Theme.Fill(Theme.Dark ? 0.22 : 0.16);
        BorderBrush = on ? Brushes.Transparent : Theme.Fill(0.12);
        BorderThickness = new Thickness(0.8);
        double to = on ? 18 : 0;
        if (animate) move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(160)) { EasingFunction = new QuadraticEase() });
        else move.X = to;
    }
}

/// Contrôle segmenté (choix exclusif).
internal sealed class Segmented : SmoothBorder
{
    private readonly List<(string Value, SmoothBorder Item, TextBlock Label)> items = new();
    public event Action<string>? Changed;
    public string Value { get; private set; }

    public Segmented(IEnumerable<(string Value, string Title)> options, string value)
    {
        Value = value;
        CornerRadius = new CornerRadius(8);
        Background = Theme.Fill(0.06);
        Padding = new Thickness(2);
        var grid = new UniformGrid { Rows = 1 };
        foreach (var (v, title) in options)
        {
            var label = Theme.Text(title, 12.5, FontWeights.Medium);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var item = new SmoothBorder { Child = label, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 5, 12, 5), Cursor = Cursors.Hand };
            var val = v;
            item.MouseLeftButtonUp += (_, e) => { e.Handled = true; Select(val, true); };
            items.Add((v, item, label));
            grid.Children.Add(item);
        }
        Child = grid;
        Select(value, false);
    }

    public void Select(string v, bool notify)
    {
        Value = v;
        foreach (var (val, item, label) in items)
        {
            bool on = val == v;
            item.Background = on ? Theme.Frozen(Theme.Dark ? Color.FromRgb(0x4A, 0x4A, 0x52) : Colors.White) : Brushes.Transparent;
            item.SetShadow(on ? 0.12 : 0, 4, 1);
            label.Foreground = on ? Theme.PrimaryBrush : Theme.SecondaryBrush;
        }
        if (notify) Changed?.Invoke(v);
    }
}

/// Rendu Markdown léger (gras, italique, `code`, liens) ligne par ligne, avec puces.
internal sealed partial class MarkdownView : Stack
{
    private string current = "";
    public double FontSize = 13.5;

    public MarkdownView()
    {
        Orientation = Orientation.Vertical;
        Spacing = 5;
    }

    public string Markdown
    {
        get => current;
        set
        {
            if (value == current) return;
            current = value;
            Render();
        }
    }

    [GeneratedRegex(@"^\d+[\.\)] ")]
    private static partial Regex Numbered();
    [GeneratedRegex(@"^#+\s*")]
    private static partial Regex Heading();
    [GeneratedRegex(@"(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\)|(?<![\w*])\*[^*\s][^*]*\*(?![\w*])|(?<![\w_])_[^_\s][^_]*_(?![\w_]))")]
    private static partial Regex InlineToken();

    private void Render()
    {
        var lines = current.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        // Réutilise les lignes déjà affichées (le texte ne fait que grandir pendant le streaming).
        while (Children.Count > lines.Count) Children.RemoveAt(Children.Count - 1);
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            string? item = null;
            foreach (var p in new[] { "- ", "• ", "* " })
                if (line.StartsWith(p)) { item = line[p.Length..]; break; }
            if (item == null && Numbered().Match(line) is { Success: true } m) item = line[m.Length..];

            string key = (item != null ? "•" : "") + line;
            if (i < Children.Count && (Children[i] as FrameworkElement)?.Tag as string == key) continue;

            var tb = Inline(item ?? line);
            FrameworkElement el;
            if (item != null)
            {
                var dot = new Ellipse { Width = 5, Height = 5, Fill = Theme.AccentBrush, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, FontSize * 0.62, 7, 0) };
                var g = new DockPanel();
                DockPanel.SetDock(dot, Dock.Left);
                g.Children.Add(dot);
                g.Children.Add(tb);
                el = g;
            }
            else el = tb;
            el.Tag = key;
            if (i < Children.Count) { Children.RemoveAt(i); Children.Insert(i, el); }
            else Children.Add(el);
        }
    }

    private TextBlock Inline(string s)
    {
        var clean = Heading().Replace(s, "");
        var tb = new TextBlock
        {
            FontFamily = Theme.Font,
            FontSize = FontSize,
            Foreground = Theme.PrimaryBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = FontSize * 1.38,
        };
        int pos = 0;
        foreach (Match m in InlineToken().Matches(clean))
        {
            if (m.Index > pos) tb.Inlines.Add(new Run(clean[pos..m.Index]));
            var t = m.Value;
            if (t.StartsWith("**")) tb.Inlines.Add(new Bold(new Run(t[2..^2])));
            else if (t.StartsWith('`'))
                tb.Inlines.Add(new Run(t[1..^1]) { FontFamily = new FontFamily("Cascadia Mono, Consolas"), Background = Theme.Fill(0.08), FontSize = FontSize * 0.92 });
            else if (t.StartsWith('['))
            {
                int close = t.IndexOf("](", StringComparison.Ordinal);
                var label = t[1..close];
                var url = t[(close + 2)..^1];
                var link = new Hyperlink(new Run(label)) { Foreground = Theme.AccentBrush };
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    link.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.ToString()) { UseShellExecute = true }); } catch { } };
                tb.Inlines.Add(link);
            }
            else tb.Inlines.Add(new Italic(new Run(t[1..^1])));
            pos = m.Index + m.Length;
        }
        if (pos < clean.Length) tb.Inlines.Add(new Run(clean[pos..]));
        return tb;
    }
}

/// Animations d'apparition (équivalent des transitions SwiftUI).
internal static class Anim
{
    public static void Reveal(FrameworkElement el, Point origin, double fromScale = 0.94, double ms = 220)
    {
        el.RenderTransformOrigin = origin;
        var st = new ScaleTransform(fromScale, fromScale);
        el.RenderTransform = st;
        var ease = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(ms);
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1, d) { EasingFunction = ease });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(fromScale, 1, d) { EasingFunction = ease });
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms * 0.8)));
    }

    public static void Show(FrameworkElement el, bool visible, Point origin, double fromScale = 0.94)
    {
        var want = visible ? Visibility.Visible : Visibility.Collapsed;
        if (el.Visibility == want) return;
        el.Visibility = want;
        if (visible) Reveal(el, origin, fromScale);
    }
}
