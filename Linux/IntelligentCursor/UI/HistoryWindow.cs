using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AppTheme = IntelligentCursor.Theme;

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
    private bool refreshing;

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

        search.TextChanged += (_, _) => Refresh();
        list.SelectionChanged += (_, _) =>
        {
            if (refreshing) return;
            selected = (list.SelectedItem as ListBoxItem)?.Tag as Guid?;
            ShowDetail();
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);

        // Effacement en deux temps (pas de boîte de dialogue modale).
        Button? clearAll = null;
        bool armed = false;
        clearAll = Form.Button("Tout effacer", async () =>
        {
            if (!armed)
            {
                armed = true;
                clearAll!.Content = "Confirmer ?";
                clearAll.Foreground = AppTheme.Frozen(AppTheme.Red);
                clearAll.Tip("Les questions, réponses et miniatures seront supprimées de cet ordinateur.");
                await Task.Delay(4000);
                if (armed) Disarm();
                return;
            }
            Disarm();
            store.Clear();
            selected = null;
        });
        void Disarm()
        {
            armed = false;
            clearAll!.Content = "Tout effacer";
            clearAll.ClearValue(Button.ForegroundProperty);
            clearAll.Tip(null);
        }
        var sidebarTop = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(clearAll, Dock.Right);
        sidebarTop.Children.Add(clearAll);
        var heading = AppTheme.Text("Historique", 15, FontWeight.SemiBold);
        heading.VerticalAlignment = VerticalAlignment.Center;
        sidebarTop.Children.Add(heading);
        var sidebar = new DockPanel { Margin = new Thickness(16, 14, 8, 14) };
        var head = AppTheme.Column(0, sidebarTop, Form.Placeholder(search, "Rechercher"));
        DockPanel.SetDock(head, Dock.Top);
        sidebar.Children.Add(head);
        sidebar.Children.Add(list);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(sidebar);
        var sep = new Border { Background = AppTheme.Fill(0.08) };
        Grid.SetColumn(sep, 1);
        grid.Children.Add(sep);
        var right = new ScrollViewer
        {
            Content = detail,
            Padding = new Thickness(28, 22, 28, 22),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        Content = grid;

        store.Changed += OnChanged;
        Closed += (_, _) => store.Changed -= OnChanged;
        Refresh();
    }

    private void OnChanged() => Ui.Post(Refresh);

    private void Refresh()
    {
        var q = (search.Text ?? "").Trim();
        var entries = store.Entries.Where(e => q.Length == 0
            || e.Question.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || e.Answer.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        refreshing = true;
        list.Items.Clear();
        foreach (var e in entries)
        {
            var title = AppTheme.Text(e.Question, 13, FontWeight.Medium);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var glyph = AppTheme.Glyph(e.Kind == "agent" ? Icons.Agent : Icons.Sparkle, 11, e.Kind == "agent" ? AppTheme.AccentBrush : AppTheme.SecondaryBrush);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            var answer = AppTheme.Text(e.Answer.Length == 0 ? "—" : e.Answer.Replace("\n", " "), 12, brush: AppTheme.SecondaryBrush, wrap: true);
            answer.MaxLines = 2;
            answer.TextTrimming = TextTrimming.CharacterEllipsis;
            var time = AppTheme.Text(e.Date.Date == DateTime.Today ? e.Date.ToString("HH:mm") : e.Date.ToString("d MMM HH:mm"), 11, brush: AppTheme.TertiaryBrush);
            var item = new ListBoxItem
            {
                Content = AppTheme.Column(3, Form.IconLabel(glyph, title, 6), answer, time),
                Tag = e.Id,
                Padding = new Thickness(10, 8, 10, 8),
                ContextMenu = ItemMenu(e),
            };
            list.Items.Add(item);
        }
        var sel = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => (Guid?)i.Tag == selected) ?? list.Items.OfType<ListBoxItem>().FirstOrDefault();
        list.SelectedItem = sel;
        refreshing = false;
        selected = sel?.Tag as Guid?;
        ShowDetail();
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
            var hint = AppTheme.Text("Tes questions et réponses apparaîtront ici.\nRien n'est enregistré en mode privé.", 12.5, brush: AppTheme.SecondaryBrush, wrap: true);
            hint.TextAlignment = TextAlignment.Center;
            var empty = AppTheme.Column(8,
                AppTheme.Glyph(Icons.History, 34, AppTheme.TertiaryBrush),
                AppTheme.Text(store.Entries.Count == 0 ? "Aucun historique" : "Aucun résultat", 17, FontWeight.SemiBold),
                hint);
            empty.ItemsH = HorizontalAlignment.Center;
            foreach (var c in empty.Children) c.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Margin = new Thickness(0, 120, 0, 0);
            detail.Content = empty;
            return;
        }

        var col = new Stack(Orientation.Vertical, 14);
        if (store.ThumbnailPath(e) is string path)
        {
            try
            {
                var img = new Image { Source = new Bitmap(path), Stretch = Stretch.Uniform, MaxHeight = 260, HorizontalAlignment = HorizontalAlignment.Left };
                col.Children.Add(new SmoothBorder
                {
                    Child = img,
                    CornerRadius = new CornerRadius(10),
                    ClipContent = true,
                    BorderBrush = AppTheme.Fill(0.1),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
            }
            catch { }
        }
        var question = new SelectableTextBlock
        {
            Text = e.Question,
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.PrimaryBrush,
        };
        var meta = new List<string> { e.Date.ToString("dddd d MMMM yyyy, HH:mm") };
        if (e.Model.Length > 0) meta.Add(e.Model);
        meta.Add(e.Kind == "agent" ? $"agent · {e.Captures} action{(e.Captures > 1 ? "s" : "")}" : $"{e.Captures} capture{(e.Captures > 1 ? "s" : "")}");
        int exchanges = PastConversations.Exchanges(e).Count;
        if (exchanges > 1) meta.Add($"conversation de {exchanges} échanges");
        col.Children.Add(AppTheme.Column(4, question, AppTheme.Text(string.Join(" · ", meta), 12, brush: AppTheme.SecondaryBrush, wrap: true)));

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
        del.Foreground = AppTheme.Frozen(AppTheme.Red);
        bool can = CanResume(e);
        var again = Form.Button("Reprendre la conversation", () => resume(e), accent: true);
        again.IsEnabled = can;
        var tip = can
            ? $"Rouvre la bulle avec cette conversation{(exchanges > 1 ? $" ({exchanges} échanges)" : "")} : tu continues là où tu t'étais arrêté."
            : ResumeUnavailable();
        // Un bouton désactivé n'affiche pas d'info-bulle : on la met sur un conteneur.
        var againHost = new Border { Child = again, Background = Brushes.Transparent };
        againHost.Tip(tip);
        col.Children.Add(AppTheme.Row(8, againHost, copy, del));
        if (!can) col.Children.Add(AppTheme.Text(tip, 11, brush: AppTheme.SecondaryBrush, wrap: true));
        detail.Content = col;
    }
}
