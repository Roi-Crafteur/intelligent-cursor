using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using AppTheme = IntelligentCursor.Theme;

namespace IntelligentCursor;

/// Fenêtre flottante transparente, au-dessus de tout, jamais activée, ignorée par la souris.
///
/// Sous X11 (et XWayland), elle est « override-redirect » : le gestionnaire de fenêtres ne la décore pas,
/// ne lui donne jamais le clavier et la place exactement où on veut. Les clics la traversent (forme d'entrée vide).
/// Linux n'a pas d'équivalent à l'exclusion des captures de Windows : CaptureGuard la masque pendant nos
/// propres captures d'écran, mais un partage d'écran la montre.
internal class FloatingWindow : Window
{
    /// Identifiant X11 de la fenêtre (0 si inconnu).
    protected nint Xid;
    /// Toujours faux sur Linux (gardé pour le code commun avec Windows).
    protected bool ExcludedFromCapture => false;
    private bool clickThrough = true;

    public FloatingWindow(bool overrideRedirect = true)
    {
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(-10000, -10000);
        FontFamily = AppTheme.Font;
        Focusable = false;
        Xid = TryGetPlatformHandle()?.Handle ?? 0;
        if (overrideRedirect && Xid != 0) X11.SetOverrideRedirect(Xid, true);
        Opened += (_, _) =>
        {
            if (Xid == 0) Xid = TryGetPlatformHandle()?.Handle ?? 0;
            ApplyClickThrough();
            Raise();
        };
        CaptureGuard.Register(this);
    }

    /// Facteur d'échelle de l'écran (pixels physiques par unité d'interface).
    protected double Scale => RenderScaling > 0 ? RenderScaling : 1;

    /// Place le coin haut-gauche (pixels physiques) et repasse au premier plan.
    protected void MoveTo(int x, int y)
    {
        Position = new PixelPoint(x, y);
        Raise();
    }

    /// Rectangle de la fenêtre en pixels physiques.
    protected Native.RECT Rect
    {
        get
        {
            var s = Scale;
            return new Native.RECT
            {
                Left = Position.X,
                Top = Position.Y,
                Right = Position.X + (int)Math.Ceiling(Bounds.Width * s),
                Bottom = Position.Y + (int)Math.Ceiling(Bounds.Height * s),
            };
        }
    }

    /// Les clics traversent la fenêtre (par défaut), ou elle les reçoit.
    public bool ClickThrough
    {
        get => clickThrough;
        set { if (clickThrough == value) return; clickThrough = value; ApplyClickThrough(); }
    }

    private void ApplyClickThrough()
    {
        IsHitTestVisible = !clickThrough;
        if (Xid != 0) X11.SetClickThrough(Xid, clickThrough);
    }

    /// Repasse au-dessus des autres fenêtres (une fenêtre normale peut passer devant une override-redirect).
    protected void Raise()
    {
        if (Xid != 0 && IsVisible) X11.With(d => { X11.XRaiseWindow(d, Xid); X11.XFlush(d); });
    }

    public void EnsureShown()
    {
        if (!IsVisible) Show();
        Raise();
    }
}

/// Masque les fenêtres de l'app le temps d'une capture d'écran faite par l'app elle-même
/// (Linux ne sait pas les exclure des captures comme Windows ou macOS).
internal static class CaptureGuard
{
    private static readonly List<WeakReference<Window>> windows = new();

    public static void Register(Window w)
    {
        lock (windows) windows.Add(new WeakReference<Window>(w));
    }

    /// Fenêtres visibles de l'app qui croisent ce rectangle (pixels physiques).
    private static List<Window> Overlapping(Native.RECT r)
    {
        var list = new List<Window>();
        lock (windows)
        {
            windows.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var wr in windows)
            {
                if (!wr.TryGetTarget(out var w) || !w.IsVisible || w.Opacity <= 0.01) continue;
                var s = w.RenderScaling > 0 ? w.RenderScaling : 1;
                int l = w.Position.X, t = w.Position.Y, rr = l + (int)(w.Bounds.Width * s), b = t + (int)(w.Bounds.Height * s);
                if (l < r.Right && r.Left < rr && t < r.Bottom && r.Top < b) list.Add(w);
            }
        }
        return list;
    }

    /// Exécute `capture` (hors du thread de l'interface) avec nos fenêtres masquées au-dessus de `area`.
    public static Task<T> Run<T>(Native.RECT area, Func<T> capture) => RunAsync(area, () => Task.FromResult(capture()));

    public static async Task<T> RunAsync<T>(Native.RECT area, Func<Task<T>> capture)
    {
        List<(Window W, double Opacity)> hidden = new();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            foreach (var w in Overlapping(area)) { hidden.Add((w, w.Opacity)); w.Opacity = 0; }
        });
        try
        {
            // Le compositeur doit avoir affiché l'image sans nos fenêtres.
            if (hidden.Count > 0) await Task.Delay(45);
            return await Task.Run(capture);  // hors du thread de l'interface
        }
        finally
        {
            if (hidden.Count > 0)
                Dispatcher.UIThread.Post(() => { foreach (var (w, o) in hidden) if (w.Opacity == 0) w.Opacity = o; });
        }
    }
}
