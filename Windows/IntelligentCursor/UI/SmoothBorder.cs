using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace IntelligentCursor;

/// Bordure aux coins « continus » comme sur macOS (squircle, lissage 60 %), à la place des arcs de cercle de WPF.
///  • le liseré fait exactement un pixel physique, tracé à l'intérieur de la forme (net à toutes les échelles) ;
///  • l'ombre est dessinée derrière, en deux couches floues (douce + contact), sans passer le contenu dans un effet :
///    le texte reste net ;
///  • ClipContent découpe le contenu (images) selon la même forme.
/// S'utilise comme un Border : Background, BorderBrush, BorderThickness, CornerRadius (coin haut gauche), Padding, Child.
internal class SmoothBorder : Border
{
    /// Lissage des coins (0 = arc de cercle, 0,6 = iOS/macOS).
    public double Smoothing { get; set; } = 0.6;
    public bool ClipContent { get; set; }

    /// Voile dessiné par-dessus le fond (survol d'un bouton en verre : le verre reste visible dessous).
    public Brush? Overlay
    {
        get => overlay;
        set { if (overlay == value) return; overlay = value; InvalidateVisual(); }
    }
    private Brush? overlay;

    private double shadowOpacity, shadowBlur, shadowDepth;
    private readonly ShadowVisual ambient = new(), contact = new();
    private readonly DrawingVisual surface = new();
    private readonly BlurEffect ambientBlur = new() { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
    private readonly BlurEffect contactBlur = new() { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };

    public SmoothBorder()
    {
        ambient.Effect = ambientBlur;
        contact.Effect = contactBlur;
        AddVisualChild(ambient);
        AddVisualChild(contact);
        AddVisualChild(surface);
        SnapsToDevicePixels = false;
        // Bords alignés sur les pixels physiques : le liseré d'un pixel reste net.
        UseLayoutRounding = true;
    }

    /// Ombre portée (0 = aucune). Valeurs comme l'ancienne DropShadowEffect.
    public void SetShadow(double opacity, double blur = 26, double depth = 6)
    {
        if (shadowOpacity == opacity && shadowBlur == blur && shadowDepth == depth) return;
        shadowOpacity = opacity;
        shadowBlur = blur;
        shadowDepth = depth;
        InvalidateVisual();
    }

    protected override int VisualChildrenCount => 3 + base.VisualChildrenCount;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => ambient,
        1 => contact,
        2 => surface,
        _ => base.GetVisualChild(index - 3),
    };

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        if (Child is UIElement child)
        {
            if (ClipContent)
            {
                // Le contenu est placé à l'intérieur de BorderThickness + Padding : la forme est décalée d'autant.
                var b = BorderThickness;
                var p = Padding;
                double ox = b.Left + p.Left, oy = b.Top + p.Top;
                var g = Squircle(new Rect(-ox, -oy, size.Width, size.Height), Radius(size), Smoothing);
                g.Freeze();
                child.Clip = g;
            }
            else if (child.Clip != null) child.ClearValue(ClipProperty);
        }
        return size;
    }

    private double Radius(Size s) => Math.Min(CornerRadius.TopLeft, Math.Min(s.Width, s.Height) / 2);

    protected override void OnRender(DrawingContext dc)
    {
        // Rien sur l'élément lui-même : tout est dans les visuels enfants (ombre derrière, surface, puis le contenu).
        var size = RenderSize;
        var rect = new Rect(size);
        double radius = Radius(size);
        double px = 1 / Math.Max(0.5, VisualTreeHelper.GetDpi(this).DpiScaleX);

        using (var c = surface.RenderOpen())
        {
            if (size.Width > 0 && size.Height > 0)
            {
                if (Background != null) c.DrawGeometry(Background, null, Squircle(rect, radius, Smoothing));
                if (overlay != null) c.DrawGeometry(overlay, null, Squircle(rect, radius, Smoothing));
                double t = BorderThickness.Left;
                if (BorderBrush != null && t > 0)
                {
                    // Liseré fin : un pixel physique (au plus l'épaisseur demandée si elle est plus large).
                    double w = t <= 1 ? px : t;
                    var inner = rect;
                    inner.Inflate(-w / 2, -w / 2);
                    if (inner.Width > 0 && inner.Height > 0)
                        c.DrawGeometry(null, new Pen(BorderBrush, w), Squircle(inner, Math.Max(0, radius - w / 2), Smoothing));
                }
            }
        }

        DrawShadow(ambient, ambientBlur, rect, radius, shadowOpacity * (Theme.Dark ? 1.6 : 1), shadowBlur, shadowDepth, 0);
        // Ombre de contact : courte et un peu plus dense, elle « pose » le panneau.
        DrawShadow(contact, contactBlur, rect, radius, shadowOpacity * (Theme.Dark ? 1.2 : 0.55), Math.Max(2, shadowBlur * 0.12), Math.Max(0.5, shadowDepth * 0.2), 0);
    }

    private void DrawShadow(DrawingVisual v, BlurEffect blur, Rect rect, double radius, double opacity, double blurRadius, double depth, double spread)
    {
        using var c = v.RenderOpen();
        if (opacity <= 0 || rect.Width <= 0 || rect.Height <= 0) return;
        blur.Radius = blurRadius;
        var r = rect;
        r.Offset(0, depth);
        r.Inflate(spread, spread);
        c.DrawGeometry(Theme.Frozen(Color.FromArgb((byte)Math.Clamp(opacity * 255, 0, 255), 0, 0, 0)), null, Squircle(r, radius, Smoothing));
    }

    /// L'ombre ne capte pas la souris (sinon cliquer à côté d'un panneau compterait comme un clic dessus).
    private sealed class ShadowVisual : DrawingVisual
    {
        protected override HitTestResult? HitTestCore(PointHitTestParameters p) => null;
        protected override GeometryHitTestResult? HitTestCore(GeometryHitTestParameters p) => null;
    }

    // MARK: Géométrie

    /// Rectangle aux coins continus (algorithme du « corner smoothing » de Figma, comme les coins d'Apple).
    public static Geometry Squircle(Rect r, double radius, double smoothing = 0.6)
    {
        double w = r.Width, h = r.Height;
        if (w <= 0 || h <= 0) return Geometry.Empty;
        double budget = Math.Min(w, h) / 2;
        radius = Math.Clamp(radius, 0, budget);
        if (radius < 0.01) return new RectangleGeometry(r);

        // Paramètres d'un coin (identiques aux quatre).
        double s = smoothing;
        double p = (1 + s) * radius;
        double maxSmoothing = budget / radius - 1;
        s = Math.Max(0, Math.Min(s, maxSmoothing));
        p = Math.Min(p, budget);
        double arcMeasure = 90 * (1 - s);
        double arc = Math.Sin(Rad(arcMeasure / 2)) * radius * Math.Sqrt(2);
        double alpha = (90 - arcMeasure) / 2;
        double p3p4 = radius * Math.Tan(Rad(alpha / 2));
        double beta = 45 * s;
        double c = p3p4 * Math.Cos(Rad(beta));
        double d = c * Math.Tan(Rad(beta));
        double b = (p - arc - c - d) / 3;
        double a = 2 * b;

        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            double x0 = r.Left, y0 = r.Top, x1 = r.Right, y1 = r.Bottom;
            var cur = new Point(x1 - p, y0);
            ctx.BeginFigure(new Point(x0 + p, y0), true, true);
            ctx.LineTo(cur, true, true);
            // Haut droit
            Bez(ctx, ref cur, a, 0, a + b, 0, a + b + c, d);
            Arc(ctx, ref cur, arc, arc, radius);
            Bez(ctx, ref cur, d, c, d, b + c, d, a + b + c);
            cur = new Point(x1, y1 - p);
            ctx.LineTo(cur, true, true);
            // Bas droit
            Bez(ctx, ref cur, 0, a, 0, a + b, -d, a + b + c);
            Arc(ctx, ref cur, -arc, arc, radius);
            Bez(ctx, ref cur, -c, d, -(b + c), d, -(a + b + c), d);
            cur = new Point(x0 + p, y1);
            ctx.LineTo(cur, true, true);
            // Bas gauche
            Bez(ctx, ref cur, -a, 0, -(a + b), 0, -(a + b + c), -d);
            Arc(ctx, ref cur, -arc, -arc, radius);
            Bez(ctx, ref cur, -d, -c, -d, -(b + c), -d, -(a + b + c));
            cur = new Point(x0, y0 + p);
            ctx.LineTo(cur, true, true);
            // Haut gauche
            Bez(ctx, ref cur, 0, -a, 0, -(a + b), d, -(a + b + c));
            Arc(ctx, ref cur, arc, -arc, radius);
            Bez(ctx, ref cur, c, -d, b + c, -d, a + b + c, -d);
        }
        g.Freeze();
        return g;
    }

    private static double Rad(double deg) => deg * Math.PI / 180;

    private static void Bez(StreamGeometryContext ctx, ref Point cur, double x1, double y1, double x2, double y2, double x, double y)
    {
        var o = cur;
        cur = new Point(o.X + x, o.Y + y);
        ctx.BezierTo(new Point(o.X + x1, o.Y + y1), new Point(o.X + x2, o.Y + y2), cur, true, true);
    }

    private static void Arc(StreamGeometryContext ctx, ref Point cur, double dx, double dy, double radius)
    {
        cur = new Point(cur.X + dx, cur.Y + dy);
        if (radius > 0.01) ctx.ArcTo(cur, new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, true);
        else ctx.LineTo(cur, true, true);
    }
}
