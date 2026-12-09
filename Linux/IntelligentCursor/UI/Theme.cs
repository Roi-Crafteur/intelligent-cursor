using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace IntelligentCursor;

/// Couleurs et polices (mêmes teintes que les apps Mac et Windows).
internal static class Theme
{
    public static readonly Color[] Aurora =
    [
        Rgb(0.36, 0.55, 1.00),
        Rgb(0.62, 0.40, 1.00),
        Rgb(1.00, 0.42, 0.72),
        Rgb(1.00, 0.70, 0.38),
        Rgb(0.30, 0.85, 0.95),
        Rgb(0.36, 0.55, 1.00),
    ];

    public static readonly Color Accent = Rgb(0.55, 0.45, 1.0);
    public static readonly Color Orange = Color.FromRgb(0xFF, 0x9F, 0x0A);
    public static readonly Color Green = Color.FromRgb(0x30, 0xD1, 0x58);
    public static readonly Color Red = Color.FromRgb(0xFF, 0x45, 0x3A);

    public static readonly FontFamily Font = new("Inter, Cantarell, Ubuntu, Noto Sans, DejaVu Sans, Liberation Sans, sans-serif");
    public static readonly FontFamily DisplayFont = Font;
    public static readonly FontFamily MonoFont = new("JetBrains Mono, Ubuntu Mono, Noto Sans Mono, DejaVu Sans Mono, Liberation Mono, monospace");
    public static readonly FontFamily IconFont = new(Icons.FontFamily);

    private static Color Rgb(double r, double g, double b) => Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));

    /// Thème sombre du bureau : réglage du portail (GNOME 42+, KDE), sinon gsettings / GTK_THEME / KDE.
    public static bool IsDark
    {
        get
        {
            try
            {
                if (Avalonia.Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant is { } v)
                    return v == Avalonia.Platform.PlatformThemeVariant.Dark;
            }
            catch { }
            if ((Environment.GetEnvironmentVariable("GTK_THEME") ?? "").EndsWith(":dark", StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                var p = Process.Start(new ProcessStartInfo("gsettings", "get org.gnome.desktop.interface color-scheme") { RedirectStandardOutput = true, UseShellExecute = false });
                if (p != null && p.WaitForExit(800) && p.StandardOutput.ReadToEnd().Contains("dark")) return true;
            }
            catch { }
            try
            {
                var kde = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kdeglobals");
                if (File.Exists(kde) && File.ReadLines(kde).Any(l => l.StartsWith("ColorScheme=") && l.Contains("Dark", StringComparison.OrdinalIgnoreCase))) return true;
            }
            catch { }
            return false;
        }
    }

    public static bool Dark = false;

    /// À appeler une fois l'application Avalonia créée.
    public static void Init()
    {
        Dark = IsDark;
        if (Avalonia.Application.Current is { } app) app.RequestedThemeVariant = Dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    public static Color Primary => Dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F);
    public static IBrush PrimaryBrush => Frozen(Primary);
    public static IBrush SecondaryBrush => Frozen(WithAlpha(Primary, 0.62));
    public static IBrush TertiaryBrush => Frozen(WithAlpha(Primary, 0.38));
    public static IBrush AccentBrush => Frozen(Accent);

    /// Fond « verre » des bulles (pas de flou d'arrière-plan sous X11 : translucide et lumineux).
    public static IBrush GlassFill => Frozen(Dark ? Color.FromArgb(0xEA, 0x26, 0x26, 0x2C) : Color.FromArgb(0xF0, 0xFA, 0xFA, 0xFC));
    public static IBrush GlassStroke => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Dark ? Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0),
            new GradientStop(Dark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0x00, 0x00, 0x00), 1),
        },
    };

    public static IBrush Fill(double alpha) => Frozen(WithAlpha(Primary, alpha));

    public static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    /// Pinceau immuable (l'équivalent d'un pinceau WPF « gelé »).
    public static IBrush Frozen(Color c) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c);

    public static IBrush SendGradient() => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Aurora[0], 0), new GradientStop(Aurora[1], 1) },
    };

    /// Ombre portée douce (BoxShadow d'une bordure).
    public static BoxShadows Shadow(double opacity = 0.2, double blur = 26, double depth = 6) =>
        new(new BoxShadow
        {
            OffsetX = 0,
            OffsetY = depth,
            Blur = blur,
            Color = WithAlpha(Colors.Black, Dark ? Math.Min(1, opacity * 1.8) : opacity),
        });

    // MARK: Fabriques

    public static TextBlock Text(string text, double size = 13.5, FontWeight? weight = null, IBrush? brush = null, bool wrap = false) => new()
    {
        Text = text,
        FontFamily = Font,
        FontSize = size,
        FontWeight = weight ?? FontWeight.Normal,
        Foreground = brush ?? PrimaryBrush,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Glyph(string glyph, double size = 12, IBrush? brush = null) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        // Les glyphes Material sont dessinés un peu plus petits que ceux de Segoe : on compense.
        FontSize = size * 1.25,
        Foreground = brush ?? SecondaryBrush,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// Panneau « verre » : arrondi, translucide, liseré lumineux et ombre douce.
    public static SmoothBorder Glass(Control? child, double radius, bool shadow = true, Thickness? padding = null)
    {
        var b = new SmoothBorder
        {
            Child = child,
            CornerRadius = new CornerRadius(radius),
            Background = GlassFill,
            BorderBrush = GlassStroke,
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(0),
        };
        if (shadow) b.SetShadow(0.16, 30, 8);
        return b;
    }

    public static Stack Row(double spacing, params Control[] children) => new(Orientation.Horizontal, spacing, children);
    public static Stack Column(double spacing, params Control[] children) => new(Orientation.Vertical, spacing, children);
}
