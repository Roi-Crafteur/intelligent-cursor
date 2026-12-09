using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IntelligentCursor;

/// Historique local des questions et réponses (jamais envoyé ailleurs).
internal sealed class HistoryWindow : Window
{
    private readonly HistoryStore store = HistoryStore.Shared;
    private readonly TextBox search = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly ListBox list = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ContentControl detail = new();
    private readonly Action<HistoryEntry> resume;
    private Guid? selected;

    /// `resume` : reprend la conversation d'une entrée dans la bulle.
    public HistoryWindow(Action<HistoryEntry> resume)
    {
        this.resume = resume;
        Title = "Historique";
        Width = 900;
        Height = 600;
        MinWidth = 640;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Form.StyleWindow(this);
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/AppIcon.png")); } catch { }

        search.TextChanged += (_, _) => Refresh();
        list.SelectionChanged += (_, _) =>
        {
            selected = (list.SelectedItem as ListBoxItem)?.Tag as Guid?;
            ShowDetail();
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        SmoothScrollViewer.Tame(list);

        var clearAll = Form.Button("Tout effacer", () =>
        {
            var r = MessageBox.Show(this, "Les questions, réponses et miniatures seront supprimées de ce PC.", "Effacer tout l'historique ?",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK) return;
            store.Clear();
            selected = null;
        });
        var sidebarTop = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(clearAll, Dock.Right);
        sidebarTop.Children.Add(clearAll);
        sidebarTop.Children.Add(Theme.Text("Historique", 15, FontWeights.SemiBold));
        var sidebar = new DockPanel { Margin = new Thickness(16, 14, 8, 14) };
        var head = Theme.Column(0, sidebarTop, Form.Placeholder(search, "Rechercher"));
        DockPanel.SetDock(head, Dock.Top);
        sidebar.Children.Add(head);
        sidebar.Children.Add(list);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(sidebar);
        var sep = new Border { Background = Theme.Fill(0.08) };
        Grid.SetColumn(sep, 1);
        grid.Children.Add(sep);
        var right = new SmoothScrollViewer { Content = detail, Padding = new Thickness(28, 22, 28, 22), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        Content = grid;

        store.Changed += OnChanged;
        Closed += (_, _) => store.Changed -= OnChanged;
        Refresh();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        var q = search.Text.Trim();
        var entries = store.Entries.Where(e => q.Length == 0
            || e.Question.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || e.Answer.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        list.Items.Clear();
        foreach (var e in entries)
        {
            var title = Theme.Text(e.Question, 13, FontWeights.Medium);
            var glyph = Theme.Glyph(e.Kind == "agent" ? Icons.Agent : Icons.Sparkle, 11, e.Kind == "agent" ? Theme.AccentBrush : Theme.SecondaryBrush);
            var answer = Theme.Text(e.Answer.Length == 0 ? "—" : e.Answer.Replace("\n", " "), 12, brush: Theme.SecondaryBrush, wrap: true);
            answer.MaxHeight = 12 * 1.4 * 2;
            answer.TextTrimming = TextTrimming.CharacterEllipsis;
            var time = Theme.Text(e.Date.Date == DateTime.Today ? e.Date.ToString("HH:mm") : e.Date.ToString("d MMM HH:mm"), 11, brush: Theme.TertiaryBrush);
            var item = new ListBoxItem
            {
                Content = Theme.Column(3, Theme.Row(6, glyph, title), answer, time),
                Tag = e.Id,
                Padding = new Thickness(10, 8, 10, 8),
                ContextMenu = ItemMenu(e),
            };
            list.Items.Add(item);
        }
        var sel = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => (Guid)i.Tag == selected) ?? list.Items.OfType<ListBoxItem>().FirstOrDefault();
        list.SelectedItem = sel;
        if (sel == null) { selected = null; ShowDetail(); }
    }

    private ContextMenu ItemMenu(HistoryEntry e)
    {
        var m = new ContextMenu();
        var again = new MenuItem { Header = "Reprendre la conversation", IsEnabled = CanResume(e) };
        again.Click += (_, _) => resume(e);
        m.Items.Add(again);
        var copy = new MenuItem { Header = "Copier la réponse" };
        copy.Click += (_, _) => ClipboardHelper.SetText(e.Answer);
        var del = new MenuItem { Header = "Supprimer" };
        del.Click += (_, _) => store.Delete(e.Id);
        m.Items.Add(copy);
        m.Items.Add(del);
        return m;
    }

    private static bool CanResume(HistoryEntry e) => PastConversations.IsRecent(e) && !Prefs.PrivateMode;

    private static string ResumeUnavailable()
    {
        if (Prefs.PrivateMode) return "Indisponible en mode privé.";
        int d = Prefs.HistoryContextDays;
        return d == 0 ? "La reprise des conversations est désactivée (Réglages › Général)."
            : $"Conversation de plus de {d} jour{(d > 1 ? "s" : "")} : augmente la durée dans Réglages › Général.";
    }

    private void ShowDetail()
    {
        var e = store.Entries.FirstOrDefault(x => x.Id == selected);
        if (e == null)
        {
            var empty = Theme.Column(8,
                Theme.Glyph(Icons.History, 34, Theme.TertiaryBrush),
                Theme.Text(store.Entries.Count == 0 ? "Aucun historique" : "Aucun résultat", 17, FontWeights.SemiBold),
                Theme.Text("Tes questions et réponses apparaîtront ici.\nRien n'est enregistré en mode privé.", 12.5, brush: Theme.SecondaryBrush, wrap: true));
            empty.ItemsH = HorizontalAlignment.Center;
            foreach (FrameworkElement c in empty.Children) c.HorizontalAlignment = HorizontalAlignment.Center;
            ((TextBlock)empty.Children[2]).TextAlignment = TextAlignment.Center;
            empty.Margin = new Thickness(0, 120, 0, 0);
            detail.Content = empty;
            return;
        }

        var col = new Stack(Orientation.Vertical, 14);
        if (store.ThumbnailPath(e) is string path)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                var img = new Image { Source = bmp, Stretch = Stretch.Uniform, MaxHeight = 260, HorizontalAlignment = HorizontalAlignment.Left };
                col.Children.Add(new SmoothBorder
                {
                    Child = img,
                    CornerRadius = new CornerRadius(10),
                    ClipContent = true,
                    BorderBrush = Theme.Fill(0.1),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
            }
            catch { }
        }
        var question = new TextBox
        {
            Text = e.Question,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0),
        };
        var meta = new List<string> { e.Date.ToString("dddd d MMMM yyyy, HH:mm") };
        if (e.Model.Length > 0) meta.Add(e.Model);
        meta.Add(e.Kind == "agent" ? $"agent · {e.Captures} action{(e.Captures > 1 ? "s" : "")}" : $"{e.Captures} capture{(e.Captures > 1 ? "s" : "")}");
        int exchanges = PastConversations.Exchanges(e).Count;
        if (exchanges > 1) meta.Add($"conversation de {exchanges} échanges");
        col.Children.Add(Theme.Column(4, question, Theme.Text(string.Join(" · ", meta), 12, brush: Theme.SecondaryBrush)));

        var answer = new MarkdownView { Markdown = e.Answer.Length == 0 ? "—" : e.Answer };
        answer.ContextMenu = ItemMenu(e);
        col.Children.Add(answer);

        Button? copy = null;
        copy = Form.Button("Copier la réponse", async () =>
        {
            if (!ClipboardHelper.SetText(e.Answer) || copy == null) return;
            copy.Content = "Copié";
            await Task.Delay(1200);
            copy.Content = "Copier la réponse";
        });
        var del = Form.Button("Supprimer", () => store.Delete(e.Id));
        del.Foreground = Theme.Frozen(Theme.Red);
        var again = Form.Button("Reprendre la conversation", () => resume(e), accent: true);
        again.IsEnabled = CanResume(e);
        // Info-bulle visible même quand le bouton est désactivé.
        ToolTipService.SetShowOnDisabled(again, true);
        again.ToolTip = CanResume(e)
            ? $"Rouvre la bulle avec cette conversation{(exchanges > 1 ? $" ({exchanges} échanges)" : "")} : tu continues là où tu t'étais arrêté."
            : ResumeUnavailable();
        col.Children.Add(Theme.Row(8, again, copy, del));
        detail.Content = col;
    }
}
