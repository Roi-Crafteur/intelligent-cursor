using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AppTheme = IntelligentCursor.Theme;

namespace IntelligentCursor;

/// Aides communes de l'interface Avalonia (équivalents des habitudes WPF du code Windows).
internal static class Ui
{
    public static readonly Cursor Hand = new(StandardCursorType.Hand);

    /// Clic gauche relâché sur le contrôle (l'équivalent de MouseLeftButtonUp).
    public static void OnClick(this Control c, Action action)
    {
        c.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            var p = e.GetPosition(c);
            if (p.X < 0 || p.Y < 0 || p.X > c.Bounds.Width || p.Y > c.Bounds.Height) return;
            e.Handled = true;
            action();
        };
    }

    public static void OnHover(this Control c, Action enter, Action leave)
    {
        c.PointerEntered += (_, _) => enter();
        c.PointerExited += (_, _) => leave();
    }

    public static void Tip(this Control c, string? text) => ToolTip.SetTip(c, text);

    public static T Dock<T>(this T c, Avalonia.Controls.Dock d) where T : Control { DockPanel.SetDock(c, d); return c; }

    /// Exécute sur le thread de l'interface.
    public static void Post(Action a) => Dispatcher.UIThread.Post(a);

    /// Zone utile et échelle de l'écran dont les limites (pixels physiques) sont données.
    public static (Native.RECT work, double scale) WorkAreaAndScale(Native.RECT bounds)
    {
        try
        {
            var screens = LinuxApp.Screens;
            if (screens != null)
            {
                var s = screens.ScreenFromPoint(new PixelPoint(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2)) ?? screens.Primary;
                if (s != null)
                {
                    var w = s.WorkingArea;
                    var work = new Native.RECT { Left = w.X, Top = w.Y, Right = w.X + w.Width, Bottom = w.Y + w.Height };
                    // Une zone utile incohérente (certains bureaux) : on garde l'écran entier.
                    if (work.Width < bounds.Width / 2 || work.Height < bounds.Height / 2 || !Intersects(work, bounds)) work = bounds;
                    return (work, s.Scaling);
                }
            }
        }
        catch { }
        return (bounds, 1);
    }

    private static bool Intersects(Native.RECT a, Native.RECT b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;
}

/// ScrollViewer (nom gardé du code Windows ; Avalonia fait déjà défiler en douceur).
internal class SmoothScrollViewer : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);
    public static void PassWheelToParent(Control c) { }
}

/// Bordure arrondie avec ombre douce et voile de survol optionnel par-dessus le contenu.
internal class SmoothBorder : Border
{
    private readonly Panel host = new();
    private readonly Border overlay = new() { IsHitTestVisible = false };
    private Control? content;

    public SmoothBorder()
    {
        host.Children.Add(overlay);
        base.Child = host;
    }

    public new Control? Child
    {
        get => content;
        set
        {
            if (content != null) host.Children.Remove(content);
            content = value;
            if (value != null) host.Children.Insert(0, value);
        }
    }

    /// Voile dessiné au-dessus du contenu (survol des boutons en verre).
    public IBrush? Overlay
    {
        get => overlay.Background;
        set
        {
            overlay.Background = value;
            overlay.CornerRadius = new CornerRadius(Math.Max(0, CornerRadius.TopLeft - Padding.Left));
            overlay.Margin = new Thickness(-Padding.Left, -Padding.Top, -Padding.Right, -Padding.Bottom);
        }
    }

    public bool ClipContent { get => ClipToBounds; set => ClipToBounds = value; }

    public void SetShadow(double opacity, double blur = 26, double depth = 6) =>
        BoxShadow = opacity <= 0 ? default : AppTheme.Shadow(opacity, blur, depth);
}

/// Pile horizontale ou verticale avec espacement entre les enfants visibles (comme HStack / VStack).
internal class Stack : Panel
{
    public Orientation Orientation { get; set; }
    public double Spacing { get; set; }
    public HorizontalAlignment ItemsH { get; set; } = HorizontalAlignment.Stretch;

    public Stack() { }

    public Stack(Orientation o, double spacing, params Control[] children)
    {
        Orientation = o;
        Spacing = spacing;
        foreach (var c in children) Children.Add(c);
    }

    protected override Size MeasureOverride(Size available)
    {
        double main = 0, cross = 0;
        int n = 0;
        foreach (var c in Children)
        {
            if (!c.IsVisible) continue;
            c.Measure(Orientation == Orientation.Horizontal ? new Size(double.PositiveInfinity, available.Height) : new Size(available.Width, double.PositiveInfinity));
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
        foreach (var c in Children)
        {
            if (!c.IsVisible) continue;
            var d = c.DesiredSize;
            if (Orientation == Orientation.Horizontal)
            {
                double h = c.VerticalAlignment == VerticalAlignment.Stretch ? final.Height : d.Height;
                double y = c.VerticalAlignment switch
                {
                    VerticalAlignment.Bottom => final.Height - h,
                    VerticalAlignment.Center => (final.Height - h) / 2,
                    _ => 0,
                };
                c.Arrange(new Rect(pos, y, d.Width, h));
                pos += d.Width + Spacing;
            }
            else
            {
                var align = c.HorizontalAlignment;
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

/// Minuterie d'animation (~60 i/s) partagée par les contrôles animés.
internal static class Frames
{
    public static event Action? Tick;
    private static readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private static int users;
    static Frames() { timer.Tick += (_, _) => Tick?.Invoke(); }
    public static void Add(Action a) { Tick += a; if (++users == 1) timer.Start(); }
    public static void Remove(Action a) { Tick -= a; if (--users <= 0) { users = 0; timer.Stop(); } }

    /// Abonne `a` tant que le contrôle est affiché dans une fenêtre.
    public static void While(Control c, Action a)
    {
        c.AttachedToVisualTree += (_, _) => Add(a);
        c.DetachedFromVisualTree += (_, _) => Remove(a);
    }
}

/// L'orbe animé : il respire au repos, pulse avec la voix, tourne vite quand il réfléchit.
internal sealed class Orb : Grid
{
    public double Speed = 0.25;
    public double Level;
    private readonly RotateTransform haloSpin = new(), coreSpin = new();
    private readonly ScaleTransform haloScale = new(1, 1), coreScale = new(1, 1);

    public Orb(double size = 26)
    {
        Width = Height = size;
        IsHitTestVisible = false;
        var halo = new Ellipse
        {
            Fill = Conic(),
            Opacity = 0.75,
            RenderTransformOrigin = RelativePoint.Center,
            RenderTransform = new TransformGroup { Children = { haloSpin, haloScale } },
            Effect = new BlurEffect { Radius = size * 0.32 },
        };
        var core = new Grid { RenderTransformOrigin = RelativePoint.Center, RenderTransform = coreScale };
        core.Children.Add(new Ellipse { Fill = Conic(), RenderTransformOrigin = RelativePoint.Center, RenderTransform = coreSpin });
        core.Children.Add(new Ellipse
        {
            Fill = new RadialGradientBrush
            {
                GradientOrigin = new RelativePoint(0.38, 0.32, RelativeUnit.Relative),
                Center = new RelativePoint(0.38, 0.32, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.45, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.45, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF), 0), new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 1) },
            },
        });
        core.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)), StrokeThickness = 0.8 });
        Children.Add(halo);
        Children.Add(core);
        Frames.While(this, Tick);
    }

    private static ConicGradientBrush Conic()
    {
        var b = new ConicGradientBrush { Center = RelativePoint.Center };
        for (int i = 0; i < AppTheme.Aurora.Length; i++) b.GradientStops.Add(new GradientStop(AppTheme.Aurora[i], i / (double)(AppTheme.Aurora.Length - 1)));
        return b;
    }

    private void Tick()
    {
        if (!IsEffectivelyVisible) return;
        double t = Environment.TickCount64 / 1000.0;
        double angle = (t * Speed * 360) % 360;
        double breathe = 1 + 0.05 * Math.Sin(t * 2.2) + Level * 0.35;
        haloSpin.Angle = angle;
        coreSpin.Angle = -angle;
        haloScale.ScaleX = haloScale.ScaleY = breathe * 1.15;
        coreScale.ScaleX = coreScale.ScaleY = breathe;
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
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(AppTheme.Aurora[0], 0), new GradientStop(AppTheme.Aurora[2], 1) },
        };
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
    private readonly LinearGradientBrush brush;

    public ShimmerText(double size = 13.5)
    {
        text = AppTheme.Text("", size, FontWeight.Medium);
        var sec = AppTheme.WithAlpha(AppTheme.Primary, 0.62);
        var hi = AppTheme.Dark ? Colors.White : AppTheme.WithAlpha(AppTheme.Primary, 0.18);
        brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = { new GradientStop(sec, 0), new GradientStop(sec, 0.35), new GradientStop(hi, 0.5), new GradientStop(sec, 0.65), new GradientStop(sec, 1) },
        };
        text.Foreground = brush;
        Content = text;
        Frames.While(this, Tick);
    }

    public string Text { get => text.Text ?? ""; set => text.Text = value; }

    private void Tick()
    {
        if (!IsEffectivelyVisible) return;
        double phase = (Environment.TickCount64 / 1000.0 * 0.7) % 1;
        double shift = phase * 2 - 1;
        brush.StartPoint = new RelativePoint(shift, 0.5, RelativeUnit.Relative);
        brush.EndPoint = new RelativePoint(1 + shift, 0.5, RelativeUnit.Relative);
    }
}

/// Petite roue de chargement.
internal sealed class Spinner : Grid
{
    private readonly RotateTransform rot = new();

    public Spinner(double size = 16)
    {
        Width = Height = size;
        var arc = new Avalonia.Controls.Shapes.Path
        {
            Stroke = AppTheme.SecondaryBrush,
            StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round,
            Data = Geometry.Parse($"M {size / 2},1 A {size / 2 - 1},{size / 2 - 1} 0 1 1 1,{size / 2}"),
            RenderTransformOrigin = RelativePoint.Center,
            RenderTransform = rot,
        };
        Children.Add(arc);
        Frames.While(this, () => rot.Angle = (Environment.TickCount64 % 900) / 900.0 * 360);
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
        Cursor = Ui.Hand;
        this.Tip(help);
        glyph = AppTheme.Glyph(symbol, 11);
        Child = glyph;
        this.OnHover(() => Background = AppTheme.Fill(0.12), () => Background = Brushes.Transparent);
        this.OnClick(() => Click?.Invoke());
    }

    public string Symbol { get => glyph.Text ?? ""; set => glyph.Text = value; }
    public void SetHelp(string help) => this.Tip(help);
    public void SetColor(IBrush b) => glyph.Foreground = b;
}

/// Bouton capsule générique (contenu libre), avec survol.
internal class PillButton : SmoothBorder
{
    public Action? Click;
    private IBrush normal;
    private readonly IBrush hover;
    public bool HoverAsOverlay { get; set; }

    public PillButton(Control content, Action click, IBrush? background = null, IBrush? hoverBackground = null, Thickness? padding = null)
    {
        Click = click;
        Child = content;
        normal = background ?? Brushes.Transparent;
        hover = hoverBackground ?? AppTheme.Fill(0.1);
        Background = normal;
        CornerRadius = new CornerRadius(100);
        Padding = padding ?? new Thickness(11, 6, 11, 6);
        Cursor = Ui.Hand;
        this.OnHover(() => { if (HoverAsOverlay) Overlay = hover; else Background = hover; },
                     () => { if (HoverAsOverlay) Overlay = null; else Background = normal; });
        this.OnClick(() => Click?.Invoke());
    }

    public void SetNormal(IBrush b)
    {
        normal = b;
        if (!IsPointerOver) Background = b;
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
            FontFamily = AppTheme.Font,
            FontSize = small ? 11.5 : 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = AppTheme.PrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Padding = new Thickness(small ? 6 : 9, 0, small ? 6 : 9, 0);
        MinWidth = small ? 22 : 28;
        Height = small ? 20 : 26;
        CornerRadius = new CornerRadius(small ? 5 : 7);
        Background = AppTheme.Frozen(AppTheme.Dark ? Color.FromRgb(0x3A, 0x3A, 0x40) : Colors.White);
        BorderBrush = AppTheme.Fill(0.14);
        BorderThickness = new Thickness(0.6);
        SetShadow(0.12, 2, 1);
        Margin = new Thickness(0, 0, 4, 0);
    }
}

/// Interrupteur.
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
        Cursor = Ui.Hand;
        knob = new Ellipse
        {
            Width = 16,
            Height = 16,
            Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0),
            RenderTransform = move,
            Effect = new DropShadowEffect { Opacity = 0.25, BlurRadius = 3, OffsetX = 0, OffsetY = 1, Color = Colors.Black },
        };
        Child = knob;
        VerticalAlignment = VerticalAlignment.Center;
        Set(on);
        this.OnClick(() =>
        {
            Set(!isOn);
            Toggled?.Invoke(isOn);
        });
    }

    public bool IsOn { get => isOn; set => Set(value); }

    private void Set(bool on)
    {
        isOn = on;
        Background = on ? AppTheme.AccentBrush : AppTheme.Fill(AppTheme.Dark ? 0.22 : 0.16);
        BorderBrush = on ? Brushes.Transparent : AppTheme.Fill(0.12);
        BorderThickness = new Thickness(0.8);
        move.X = on ? 18 : 0;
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
        Background = AppTheme.Fill(0.06);
        Padding = new Thickness(2);
        var grid = new UniformGrid { Rows = 1 };
        foreach (var (v, title) in options)
        {
            var label = AppTheme.Text(title, 12.5, FontWeight.Medium);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var item = new SmoothBorder { Child = label, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 5, 12, 5), Cursor = Ui.Hand, Background = Brushes.Transparent };
            var val = v;
            item.OnClick(() => Select(val, true));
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
            item.Background = on ? AppTheme.Frozen(AppTheme.Dark ? Color.FromRgb(0x4A, 0x4A, 0x52) : Colors.White) : Brushes.Transparent;
            item.SetShadow(on ? 0.12 : 0, 4, 1);
            label.Foreground = on ? AppTheme.PrimaryBrush : AppTheme.SecondaryBrush;
        }
        if (notify) Changed?.Invoke(v);
    }
}

/// Pastille cliquable (modèles d'instructions, préréglages).
internal sealed class Chip : SmoothBorder
{
    private readonly TextBlock text;
    public Chip(string title, Action click)
    {
        text = AppTheme.Text(title, 12, FontWeight.Medium);
        Child = text;
        Padding = new Thickness(10, 5, 10, 5);
        CornerRadius = new CornerRadius(100);
        Cursor = Ui.Hand;
        BorderThickness = new Thickness(1);
        this.OnClick(click);
        SetSelected(false);
    }

    public void SetSelected(bool on)
    {
        Background = on ? AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.18)) : AppTheme.Fill(0.06);
        BorderBrush = on ? AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.5)) : Brushes.Transparent;
        text.Foreground = on ? AppTheme.AccentBrush : AppTheme.PrimaryBrush;
    }
}

/// Rendu Markdown léger (gras, italique, `code`, liens) ligne par ligne, avec puces.
internal sealed partial class MarkdownView : Stack
{
    private string current = "";
    public new double FontSize = 13.5;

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
        while (Children.Count > lines.Count) Children.RemoveAt(Children.Count - 1);
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            string? item = null;
            foreach (var p in new[] { "- ", "• ", "* " })
                if (line.StartsWith(p)) { item = line[p.Length..]; break; }
            if (item == null && Numbered().Match(line) is { Success: true } m) item = line[m.Length..];

            string key = (item != null ? "•" : "") + line;
            if (i < Children.Count && Children[i].Tag as string == key) continue;

            var tb = Inline(item ?? line);
            Control el;
            if (item != null)
            {
                var dot = new Ellipse { Width = 5, Height = 5, Fill = AppTheme.AccentBrush, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, FontSize * 0.62, 7, 0) };
                var g = new DockPanel();
                DockPanel.SetDock(dot, Avalonia.Controls.Dock.Left);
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
        var tb = new SelectableTextBlock
        {
            FontFamily = AppTheme.Font,
            FontSize = FontSize,
            Foreground = AppTheme.PrimaryBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = FontSize * 1.38,
            Inlines = new InlineCollection(),
        };
        int pos = 0;
        foreach (Match m in InlineToken().Matches(clean))
        {
            if (m.Index > pos) tb.Inlines!.Add(new Run(clean[pos..m.Index]));
            var t = m.Value;
            if (t.StartsWith("**")) tb.Inlines!.Add(new Run(t[2..^2]) { FontWeight = FontWeight.Bold });
            else if (t.StartsWith('`'))
                tb.Inlines!.Add(new Run(t[1..^1]) { FontFamily = AppTheme.MonoFont, Background = AppTheme.Fill(0.08), FontSize = FontSize * 0.92 });
            else if (t.StartsWith('['))
            {
                int close = t.IndexOf("](", StringComparison.Ordinal);
                var label = t[1..close];
                var url = t[(close + 2)..^1];
                var link = new TextBlock { Text = label, Foreground = AppTheme.AccentBrush, FontSize = FontSize, Cursor = Ui.Hand, TextDecorations = TextDecorations.Underline };
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    link.OnClick(() => Form.Open(uri.ToString()));
                tb.Inlines!.Add(new InlineUIContainer(link) { BaselineAlignment = BaselineAlignment.TextBottom });
            }
            else tb.Inlines!.Add(new Run(t[1..^1]) { FontStyle = FontStyle.Italic });
            pos = m.Index + m.Length;
        }
        if (pos < clean.Length) tb.Inlines!.Add(new Run(clean[pos..]));
        return tb;
    }
}

/// Animations d'apparition (équivalent des transitions SwiftUI).
internal static class Anim
{
    public static void Reveal(Control el, RelativePoint origin, double fromScale = 0.94, double ms = 220)
    {
        el.RenderTransformOrigin = origin;
        var st = new ScaleTransform(fromScale, fromScale);
        el.RenderTransform = st;
        el.Opacity = 0;
        long start = Environment.TickCount64;
        var ease = new BackEaseOut();
        void Step()
        {
            double t = Math.Min(1, (Environment.TickCount64 - start) / ms);
            double k = fromScale + (1 - fromScale) * Math.Min(1.04, ease.Ease(t) * 0.25 + t * 0.75);
            st.ScaleX = st.ScaleY = t >= 1 ? 1 : k;
            el.Opacity = Math.Min(1, t / 0.8);
            if (t >= 1) Frames.Remove(Step);
        }
        Frames.Add(Step);
    }

    public static void Show(Control el, bool visible, RelativePoint origin, double fromScale = 0.94)
    {
        if (el.IsVisible == visible) return;
        el.IsVisible = visible;
        if (visible) Reveal(el, origin, fromScale);
    }
}
