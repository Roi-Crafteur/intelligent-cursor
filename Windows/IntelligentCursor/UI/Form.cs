using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace IntelligentCursor;

/// Briques des fenêtres de réglages (équivalent du Form « grouped » de macOS).
internal static class Form
{
    public static Brush CardFill => Theme.Frozen(Theme.Dark ? Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));

    /// Section : titre, carte arrondie de lignes séparées par un filet, note en dessous.
    public static FrameworkElement Section(string? header, string? footer, params UIElement[] rows)
    {
        var col = new Stack(Orientation.Vertical, 6) { Margin = new Thickness(0, 0, 0, 18) };
        if (header != null)
        {
            var h = Theme.Text(header, 13, FontWeights.SemiBold);
            h.Margin = new Thickness(4, 0, 0, 2);
            col.Children.Add(h);
        }
        var inner = new Stack(Orientation.Vertical, 0);
        bool first = true;
        foreach (var r in rows)
        {
            if (!first) inner.Children.Add(new Border { Height = 1, Background = Theme.Fill(0.07), Margin = new Thickness(14, 0, 0, 0) });
            first = false;
            if (r is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(14, 10, 14, 10);
            inner.Children.Add(r);
        }
        col.Children.Add(new SmoothBorder
        {
            Child = inner,
            CornerRadius = new CornerRadius(8),
            Background = CardFill,
            BorderBrush = Theme.Fill(0.08),
            BorderThickness = new Thickness(1),
        });
        if (footer != null) col.Children.Add(Footer(footer));
        return col;
    }

    public static TextBlock Footer(string text)
    {
        var f = Theme.Text(text, 11, brush: Theme.SecondaryBrush, wrap: true);
        f.Margin = new Thickness(4, 0, 4, 0);
        return f;
    }

    /// Ligne « libellé à gauche, contrôle à droite ».
    public static FrameworkElement Row(UIElement left, UIElement? right)
    {
        var d = new DockPanel { LastChildFill = true };
        if (right != null)
        {
            if (right is FrameworkElement r) { r.VerticalAlignment = VerticalAlignment.Center; r.Margin = new Thickness(12, 0, 0, 0); }
            DockPanel.SetDock(right, Dock.Right);
            d.Children.Add(right);
        }
        if (left is FrameworkElement l) l.VerticalAlignment = VerticalAlignment.Center;
        d.Children.Add(left);
        return d;
    }

    /// Icône à gauche, texte (qui peut passer à la ligne) à droite.
    public static FrameworkElement IconLabel(FrameworkElement icon, UIElement label, double spacing = 12)
    {
        var d = new DockPanel();
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, spacing, 0);
        DockPanel.SetDock(icon, Dock.Left);
        d.Children.Add(icon);
        d.Children.Add(label);
        return d;
    }

    public static FrameworkElement Labeled(string title, string? detail)
    {
        var t = Theme.Text(title, 13);
        if (detail == null) return t;
        return Theme.Column(2, t, Theme.Text(detail, 11, brush: Theme.SecondaryBrush, wrap: true));
    }

    /// Interrupteur avec icône, titre et explication (accent quand activé).
    public static FrameworkElement ModeToggle(string glyph, string title, string detail, string key, Action<bool>? changed = null)
    {
        var g = Theme.Glyph(glyph, 16);
        g.Width = 24;
        var sw = new Switch(Prefs.GetBool(key));
        void Paint(bool on) => g.Foreground = on ? Theme.AccentBrush : Theme.SecondaryBrush;
        Paint(sw.IsOn);
        sw.Toggled += on => { Prefs.Set(key, on); Paint(on); changed?.Invoke(on); };
        return Row(IconLabel(g, Labeled(title, detail)), sw);
    }

    public static FrameworkElement Toggle(string title, string key, string? detail = null, Action<bool>? changed = null)
    {
        var sw = new Switch(Prefs.GetBool(key));
        sw.Toggled += on => { Prefs.Set(key, on); changed?.Invoke(on); };
        return Row(Labeled(title, detail), sw);
    }

    public static ComboBox Picker(IEnumerable<(string Value, string Title)> options, string current, Action<string> changed)
    {
        var cb = new ComboBox { MinWidth = 220 };
        SmoothScrollViewer.PassWheelToParent(cb);
        foreach (var (v, t) in options) cb.Items.Add(new ComboBoxItem { Content = t, Tag = v });
        cb.SelectedItem = cb.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? cb.Items[0];
        cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is ComboBoxItem i) changed((string)i.Tag); };
        return cb;
    }

    public static Button Button(string title, Action click, bool accent = false)
    {
        var b = new Button { Content = title, Padding = new Thickness(12, 5, 12, 5), MinHeight = 30 };
        if (accent && Application.Current.TryFindResource("AccentButtonStyle") is Style st) b.Style = st;
        else if (accent) { b.Background = Theme.AccentBrush; b.Foreground = Brushes.White; }
        b.Click += (_, _) => click();
        return b;
    }

    public static TextBlock Link(string text, Action click, double size = 11.5)
    {
        var t = Theme.Text(text, size, brush: Theme.AccentBrush);
        t.Cursor = Cursors.Hand;
        t.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return t;
    }

    public static void Open(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception e) { Log.Error("Ouverture de " + uri, e); }
    }

    /// Champ de texte avec texte indicatif.
    /// Petit champ numérique (chiffres seulement), borné à [min, max] quand il perd le focus.
    public static TextBox NumberBox(int value, int min, int max, Action<int> changed, double width = 64)
    {
        var box = new TextBox { Text = value.ToString(), Width = width, TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center };
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit);
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            if (!(e.DataObject.GetData(typeof(string)) is string t && t.All(char.IsDigit))) e.CancelCommand();
        });
        box.TextChanged += (_, _) =>
        {
            if (int.TryParse(box.Text, out var n) && n >= min && n <= max) changed(n);
        };
        box.LostFocus += (_, _) =>
        {
            int n = int.TryParse(box.Text, out var v) ? Math.Clamp(v, min, max) : min;
            if (box.Text != n.ToString()) box.Text = n.ToString();
            changed(n);
        };
        return box;
    }

    public static Grid Placeholder(TextBox box, string hint)
    {
        var g = new Grid();
        var p = Theme.Text(hint, 13, brush: Theme.TertiaryBrush);
        p.IsHitTestVisible = false;
        p.Margin = new Thickness(11, 7, 0, 0);
        p.VerticalAlignment = box.AcceptsReturn ? VerticalAlignment.Top : VerticalAlignment.Center;
        void Sync() => p.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Sync();
        Sync();
        g.Children.Add(box);
        g.Children.Add(p);
        return g;
    }

    /// Fenêtre de réglages au style Windows 11 (thème Fluent, fond Mica, barre de titre sombre si besoin).
    public static void StyleWindow(Window w)
    {
        w.UseLayoutRounding = true;
        try { w.ThemeMode = ThemeMode.System; } catch (Exception e) { Log.Info($"Thème Fluent indisponible : {e.Message}"); }
        w.FontFamily = Theme.Font;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Ideal);
        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            int dark = Theme.Dark ? 1 : 0;
            Native.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        };
    }
}

/// Pastille cliquable (modèles d'instructions).
internal sealed class Chip : SmoothBorder
{
    private readonly TextBlock text;
    public Chip(string title, Action click)
    {
        text = Theme.Text(title, 12, FontWeights.Medium);
        Child = text;
        Padding = new Thickness(10, 5, 10, 5);
        CornerRadius = new CornerRadius(100);
        Cursor = Cursors.Hand;
        BorderThickness = new Thickness(1);
        MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        SetSelected(false);
    }

    public void SetSelected(bool on)
    {
        Background = on ? Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.18)) : Theme.Fill(0.06);
        BorderBrush = on ? Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.5)) : Brushes.Transparent;
        text.Foreground = on ? Theme.AccentBrush : Theme.PrimaryBrush;
    }
}
