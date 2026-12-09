using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace IntelligentCursor;

/// Couleurs et polices (mêmes teintes que l'app Mac).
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

    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    public static readonly FontFamily IconFont = new(Icons.FontFamily);

    private static Color Rgb(double r, double g, double b) => Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));

    /// Thème sombre de Windows (Paramètres › Personnalisation › Couleurs).
    public static bool IsDark
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }
    }

    public static bool Dark = IsDark;

    public static Color Primary => Dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F);
    public static Brush PrimaryBrush => Frozen(Primary);
    public static Brush SecondaryBrush => Frozen(WithAlpha(Primary, 0.62));
    public static Brush TertiaryBrush => Frozen(WithAlpha(Primary, 0.38));
    public static Brush AccentBrush => Frozen(Accent);

    /// Fond « verre » des bulles (sans flou d'arrière-plan sur Windows : translucide et lumineux).
    public static Brush GlassFill => Frozen(Dark ? Color.FromArgb(0xE8, 0x26, 0x26, 0x2C) : Color.FromArgb(0xEE, 0xFA, 0xFA, 0xFC));
    public static Brush GlassStroke
    {
        get
        {
            var b = new LinearGradientBrush(
                Dark ? Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF),
                Dark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0x00, 0x00, 0x00), 90);
            b.Freeze();
            return b;
        }
    }

    public static Brush Fill(double alpha) => Frozen(WithAlpha(Primary, alpha));

    public static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    public static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static LinearGradientBrush SendGradient()
    {
        var b = new LinearGradientBrush(Aurora[0], Aurora[1], new Point(0, 0), new Point(1, 1));
        b.Freeze();
        return b;
    }

    public static Effect Shadow(double opacity = 0.2, double blur = 26, double depth = 6) => new DropShadowEffect
    {
        Color = Colors.Black,
        Opacity = Dark ? Math.Min(1, opacity * 1.8) : opacity,
        BlurRadius = blur,
        ShadowDepth = depth,
        Direction = 270,
        RenderingBias = RenderingBias.Performance,
    };

    // MARK: Fabriques

    public static TextBlock Text(string text, double size = 13.5, FontWeight? weight = null, Brush? brush = null, bool wrap = false)
    {
        var t = new TextBlock
        {
            Text = text,
            FontFamily = Font,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = brush ?? PrimaryBrush,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };
        TextOptions.SetTextFormattingMode(t, TextFormattingMode.Ideal);
        return t;
    }

    public static TextBlock Glyph(string glyph, double size = 12, Brush? brush = null) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        FontSize = size,
        Foreground = brush ?? SecondaryBrush,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// Panneau « verre » : arrondi, translucide, liseré lumineux et ombre douce.
    public static SmoothBorder Glass(UIElement? child, double radius, bool shadow = true, Thickness? padding = null)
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

    public static Stack Row(double spacing, params UIElement[] children) => new Stack(Orientation.Horizontal, spacing, children);
    public static Stack Column(double spacing, params UIElement[] children) => new Stack(Orientation.Vertical, spacing, children);
}
