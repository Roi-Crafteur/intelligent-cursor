using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace IntelligentCursor;

/// Défilement proportionnel et doux.
/// WPF fait défiler d'un pas fixe (3 lignes, 48 px) à CHAQUE événement de molette, quelle que soit son amplitude :
/// un pavé tactile ou une molette « fluide » envoie des dizaines de petits événements par geste, et la page
/// part beaucoup trop vite. Ici, le déplacement suit l'amplitude réelle (comme les apps Windows natives),
/// avec un léger amorti ; en bout de course, la molette passe au défilement parent.
internal class SmoothScrollViewer : ScrollViewer
{
    private double target = double.NaN;
    private bool animating;

    public SmoothScrollViewer()
    {
        CanContentScroll = false;   // défilement au pixel près
        PanningMode = PanningMode.VerticalOnly;
    }

    /// Pixels par unité de molette (120 = un cran) : réglage « lignes par cran » de Windows × 16 px.
    public static double PixelsPerDelta => Math.Clamp(SystemParameters.WheelScrollLines, 1, 10) * 16.0 / 120.0;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        if (ScrollableHeight <= 0) return;   // rien à faire défiler : le parent s'en charge
        double from = double.IsNaN(target) ? VerticalOffset : target;
        double next = Math.Clamp(from - e.Delta * PixelsPerDelta, 0, ScrollableHeight);
        if (Math.Abs(next - from) < 0.01 && Math.Abs(next - VerticalOffset) < 0.5) return;   // en butée
        e.Handled = true;
        target = next;
        if (!animating)
        {
            animating = true;
            CompositionTarget.Rendering += Step;
        }
    }

    private void Step(object? sender, EventArgs e)
    {
        if (double.IsNaN(target) || !IsLoaded) { Stop(); return; }
        target = Math.Clamp(target, 0, ScrollableHeight);
        double delta = target - VerticalOffset;
        if (Math.Abs(delta) < 0.5)
        {
            ScrollToVerticalOffset(target);
            Stop();
            return;
        }
        ScrollToVerticalOffset(VerticalOffset + delta * 0.3);
    }

    private void Stop()
    {
        CompositionTarget.Rendering -= Step;
        animating = false;
        target = double.NaN;
    }

    /// Même correction pour un contrôle qui contient son propre ScrollViewer (ListBox…).
    public static void Tame(Control control)
    {
        ScrollViewer.SetCanContentScroll(control, false);
        control.PreviewMouseWheel += (_, e) =>
        {
            if (FindScroller(control) is not ScrollViewer sv || sv.ScrollableHeight <= 0) return;
            double next = Math.Clamp(sv.VerticalOffset - e.Delta * PixelsPerDelta, 0, sv.ScrollableHeight);
            if (Math.Abs(next - sv.VerticalOffset) < 0.01) return;
            sv.ScrollToVerticalOffset(next);
            e.Handled = true;
        };
    }

    /// Une liste déroulante fermée ne change pas de valeur à la molette : le défilement va à la page.
    public static void PassWheelToParent(Control control)
    {
        control.PreviewMouseWheel += (_, e) =>
        {
            if (control is ComboBox { IsDropDownOpen: true }) return;
            e.Handled = true;
            if (VisualTreeHelper.GetParent(control) is UIElement parent)
            {
                parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                {
                    RoutedEvent = MouseWheelEvent,
                    Source = control,
                });
            }
        };
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        if (root is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScroller(VisualTreeHelper.GetChild(root, i)) is ScrollViewer found) return found;
        return null;
    }
}
