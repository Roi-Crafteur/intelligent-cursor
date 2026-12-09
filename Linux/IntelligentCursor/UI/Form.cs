using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using AppTheme = IntelligentCursor.Theme;

namespace IntelligentCursor;

/// Briques des fenêtres de réglages (équivalent du Form « grouped » de macOS).
internal static class Form
{
    public static IBrush CardFill => AppTheme.Frozen(AppTheme.Dark ? Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));

    /// Section : titre, carte arrondie de lignes séparées par un filet, note en dessous.
    public static Control Section(string? header, string? footer, params Control[] rows)
    {
        var col = new Stack(Orientation.Vertical, 6) { Margin = new Thickness(0, 0, 0, 18) };
        if (header != null)
        {
            var h = AppTheme.Text(header, 13, FontWeight.SemiBold);
            h.Margin = new Thickness(4, 0, 0, 2);
            col.Children.Add(h);
        }
        var inner = new Stack(Orientation.Vertical, 0);
        bool first = true;
        foreach (var r in rows)
        {
            if (!first) inner.Children.Add(new Border { Height = 1, Background = AppTheme.Fill(0.07), Margin = new Thickness(14, 0, 0, 0) });
            first = false;
            if (r.Margin == default) r.Margin = new Thickness(14, 10, 14, 10);
            inner.Children.Add(r);
        }
        col.Children.Add(new SmoothBorder
        {
            Child = inner,
            CornerRadius = new CornerRadius(8),
            Background = CardFill,
            BorderBrush = AppTheme.Fill(0.08),
            BorderThickness = new Thickness(1),
        });
        if (footer != null) col.Children.Add(Footer(footer));
        return col;
    }

    public static TextBlock Footer(string text)
    {
        var f = AppTheme.Text(text, 11, brush: AppTheme.SecondaryBrush, wrap: true);
        f.Margin = new Thickness(4, 0, 4, 0);
        return f;
    }

    /// Ligne « libellé à gauche, contrôle à droite ».
    public static Control Row(Control left, Control? right)
    {
        var d = new DockPanel { LastChildFill = true };
        if (right != null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            right.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right);
            d.Children.Add(right);
        }
        left.VerticalAlignment = VerticalAlignment.Center;
        d.Children.Add(left);
        return d;
    }

    /// Icône à gauche, texte (qui peut passer à la ligne) à droite.
    public static Control IconLabel(Control icon, Control label, double spacing = 12)
    {
        var d = new DockPanel();
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, spacing, 0);
        DockPanel.SetDock(icon, Dock.Left);
        d.Children.Add(icon);
        d.Children.Add(label);
        return d;
    }

    public static Control Labeled(string title, string? detail)
    {
        var t = AppTheme.Text(title, 13);
        if (detail == null) return t;
        return AppTheme.Column(2, t, AppTheme.Text(detail, 11, brush: AppTheme.SecondaryBrush, wrap: true));
    }

    /// Interrupteur avec icône, titre et explication (accent quand activé).
    public static Control ModeToggle(string glyph, string title, string detail, string key, Action<bool>? changed = null)
    {
        var g = AppTheme.Glyph(glyph, 16);
        g.Width = 24;
        var sw = new Switch(Prefs.GetBool(key));
        void Paint(bool on) => g.Foreground = on ? AppTheme.AccentBrush : AppTheme.SecondaryBrush;
        Paint(sw.IsOn);
        sw.Toggled += on => { Prefs.Set(key, on); Paint(on); changed?.Invoke(on); };
        return Row(IconLabel(g, Labeled(title, detail)), sw);
    }

    public static Control Toggle(string title, string key, string? detail = null, Action<bool>? changed = null)
    {
        var sw = new Switch(Prefs.GetBool(key));
        sw.Toggled += on => { Prefs.Set(key, on); changed?.Invoke(on); };
        return Row(Labeled(title, detail), sw);
    }

    public static ComboBox Picker(IEnumerable<(string Value, string Title)> options, string current, Action<string> changed)
    {
        var cb = new ComboBox { MinWidth = 220 };
        foreach (var (v, t) in options) cb.Items.Add(new ComboBoxItem { Content = t, Tag = v });
        cb.SelectedItem = cb.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == current) ?? cb.Items.OfType<ComboBoxItem>().FirstOrDefault();
        cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is ComboBoxItem { Tag: string v }) changed(v); };
        return cb;
    }

    public static Button Button(string title, Action click, bool accent = false)
    {
        var b = new Button { Content = title, Padding = new Thickness(12, 5, 12, 5), MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    public static TextBlock Link(string text, Action click, double size = 11.5)
    {
        var t = AppTheme.Text(text, size, brush: AppTheme.AccentBrush);
        t.Cursor = Ui.Hand;
        t.OnClick(click);
        return t;
    }

    /// Ouvre une adresse ou un fichier avec l'application par défaut (xdg-open).
    public static void Open(string uri)
    {
        try { Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { uri }, UseShellExecute = false }); }
        catch (Exception e) { Log.Error("Ouverture de " + uri, e); }
    }

    /// Petit champ numérique (chiffres seulement), borné à [min, max] quand il perd le focus.
    public static TextBox NumberBox(int value, int min, int max, Action<int> changed, double width = 64)
    {
        var box = new TextBox { Text = value.ToString(), Width = width, TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center };
        box.AddHandler(InputElement.TextInputEvent, (_, e) => { if (e.Text is { } t && !t.All(char.IsDigit)) e.Handled = true; }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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

    /// Champ de texte avec texte indicatif (Avalonia : Watermark).
    public static Control Placeholder(TextBox box, string hint)
    {
        box.Watermark = hint;
        return box;
    }

    /// Fenêtre de réglages : thème du bureau, police de l'app.
    public static void StyleWindow(Window w)
    {
        w.FontFamily = AppTheme.Font;
        w.Background = AppTheme.Frozen(AppTheme.Dark ? Color.FromRgb(0x20, 0x20, 0x24) : Color.FromRgb(0xF3, 0xF3, 0xF5));
        try { w.Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://intelligent-cursor/Assets/AppIcon.png"))); } catch { }
    }
}
