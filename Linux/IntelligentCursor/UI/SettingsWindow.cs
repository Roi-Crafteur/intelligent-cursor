using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AppTheme = IntelligentCursor.Theme;

namespace IntelligentCursor;

/// Réglages : barre latérale (avec recherche) groupée en Utilisation / Intelligence / Système, une page par sujet.
internal sealed class SettingsWindow : Window
{
    private enum Page { General, Discretion, Silent, Commands, Intelligence, Agent, Limits, Permissions, Updates, Journal }

    private sealed record PageInfo(Page Page, string Group, string Title, string Subtitle, string Glyph, Color Tint, string Keywords);

    private static readonly PageInfo[] Pages =
    [
        new(Page.General, "UTILISATION", "Général", "Ce qui se passe quand tu appelles l'app, et comment elle te répond.", Icons.Settings, Color.FromRgb(0x8E, 0x8E, 0x93),
            "sélection surligné gestionnaire fichiers joindre bulle traversante souris web recherche météo pointeur vidéo voix lire haute langue mémoire conversations historique jours"),
        new(Page.Discretion, "UTILISATION", "Discrétion", "Rendre la bulle presque invisible, et ne rien garder.", Icons.EyeOff, Color.FromRgb(0x5E, 0x5C, 0xE6),
            "discret invisible semi visible verre transparent privé historique capture"),
        new(Page.Silent, "UTILISATION", "Question silencieuse", "Un raccourci, ton écran, une réponse, sans ouvrir de bulle.", Icons.Dot, Color.FromRgb(0x30, 0xB0, 0xC7),
            "silencieuse point survol surbrillance écrire écran annoter copier frappe taper clic agent automatique question préenregistrée indicateur voile soulignement manuscrite encre"),
        new(Page.Commands, "UTILISATION", "Raccourcis", "Le déclencheur et le raccourci de chaque action.", Icons.Keyboard, Color.FromRgb(0x0A, 0x84, 0xFF),
            "commandes raccourcis clavier touche déclencheur ctrl alt copier coller"),
        new(Page.Intelligence, "INTELLIGENCE", "Modèle et réponses", "Qui répond, avec quel modèle, et dans quel style.", Icons.Sparkle, Color.FromRgb(0xAF, 0x52, 0xDE),
            "fournisseur clé api anthropic claude openai mistral ollama local modèle opus sonnet haiku réflexion effort humanize style instructions personnalisées"),
        new(Page.Agent, "INTELLIGENCE", "Mode Agent", "Claude utilise ta souris et ton clavier pour faire la tâche.", Icons.Agent, Color.FromRgb(0xFF, 0x9F, 0x0A),
            "agent souris clavier automatique demander confirmer rapide opus"),
        new(Page.Limits, "INTELLIGENCE", "Limite d'appels", "Plafonner le nombre de requêtes envoyées à l'API.", Icons.Clock, Color.FromRgb(0xFF, 0x37, 0x5F),
            "limite rate limit appels quota coût minute heure écart préréglage"),
        new(Page.Permissions, "SYSTÈME", "Autorisations", "Ce que Linux doit autoriser pour que l'app fonctionne.", Icons.Lock, Color.FromRgb(0x30, 0xD1, 0x58),
            "autorisations raccourci global micro reconnaissance vocale dictée whisper modèle langue wayland groupe input capture synthèse"),
        new(Page.Updates, "SYSTÈME", "Mises à jour", "Recevoir les nouvelles versions automatiquement.", Icons.Download, Color.FromRgb(0x32, 0xAD, 0xE6),
            "mise à jour version github dépôt release"),
        new(Page.Journal, "SYSTÈME", "Journal", "Ce que l'app a fait, pour comprendre un problème et l'envoyer.", Icons.Document, Color.FromRgb(0xA2, 0x84, 0x5E),
            "journal log logs erreurs exporter diagnostic bug problème plantage détaillé"),
    ];

    private const string LastPageKey = "settingsPage";

    private readonly ContentControl page = new();
    private readonly ScrollViewer scroll;
    private readonly Stack header = new(Orientation.Horizontal, 12);
    private readonly Stack list = new(Orientation.Vertical, 2);
    private readonly List<(PageInfo Info, SmoothBorder Row, TextBlock Title, Border Badge)> rows = new();
    private readonly List<(string Group, TextBlock Label)> groupLabels = new();
    private readonly TextBox search = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 28 };
    private readonly TextBlock noResult = AppTheme.Text("Aucun réglage ne correspond.", 12, brush: AppTheme.SecondaryBrush);
    private readonly Func<bool> hookRunning;
    private readonly Action retryHook;
    private readonly DispatcherTimer badgeTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Page current;
    private DispatcherTimer? permissionTimer;
    private Action? updaterHandler;

    // État de la page Autorisations (gardé entre deux reconstructions).
    private CancellationTokenSource? modelDownload;
    private string? modelProgress;
    private string? inputNote;
    private string? screenshotNote;
    private Action? rebuildPermissions;

    public SettingsWindow(Func<bool> hookRunning, Action retryHook)
    {
        this.hookRunning = hookRunning;
        this.retryHook = retryHook;
        Title = "Intelligent Cursor — Réglages";
        Width = 940;
        Height = 720;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Form.StyleWindow(this);

        // Barre latérale
        var brand = AppTheme.Row(10, new Orb(26) { Speed = 0.12 }, AppTheme.Column(0,
            AppTheme.Text("Intelligent Cursor", 13, FontWeight.SemiBold),
            AppTheme.Text($"Version {Updater.CurrentVersion}", 10.5, brush: AppTheme.SecondaryBrush)));
        foreach (var c in brand.Children) c.VerticalAlignment = VerticalAlignment.Center;
        brand.Margin = new Thickness(16, 18, 16, 12);

        search.TextChanged += (_, _) => Filter();
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && rows.FirstOrDefault(r => r.Row.IsVisible) is { Row: not null } first) Select(first.Info.Page);
            if (e.Key == Key.Escape) search.Text = "";
        };
        var searchBox = new SmoothBorder
        {
            Child = Form.IconLabel(AppTheme.Glyph(Icons.Search, 11.5, AppTheme.SecondaryBrush), Form.Placeholder(search, "Rechercher un réglage"), 4),
            Background = AppTheme.Fill(0.06),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 1, 6, 1),
            Margin = new Thickness(12, 0, 12, 10),
        };

        string? lastGroup = null;
        foreach (var info in Pages)
        {
            if (info.Group != lastGroup)
            {
                var g = AppTheme.Text(info.Group, 10, FontWeight.SemiBold, AppTheme.TertiaryBrush);
                g.Margin = new Thickness(10, lastGroup == null ? 4 : 12, 0, 3);
                groupLabels.Add((info.Group, g));
                list.Children.Add(g);
                lastGroup = info.Group;
            }
            list.Children.Add(SidebarRow(info));
        }
        noResult.Margin = new Thickness(10);
        noResult.IsVisible = false;
        list.Children.Add(noResult);
        list.Margin = new Thickness(8, 0, 8, 12);

        var sideScroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var side = new DockPanel { Background = AppTheme.Fill(0.035) };
        var sideTop = AppTheme.Column(0, brand, searchBox);
        DockPanel.SetDock(sideTop, Dock.Top);
        side.Children.Add(sideTop);
        side.Children.Add(sideScroll);

        // Contenu
        header.Margin = new Thickness(28, 22, 28, 10);
        scroll = new ScrollViewer
        {
            Content = page,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(26, 4, 26, 10),
        };
        var main = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        main.Children.Add(header);
        main.Children.Add(scroll);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var divider = new Border { Background = AppTheme.Fill(0.08) };
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(main, 2);
        root.Children.Add(side);
        root.Children.Add(divider);
        root.Children.Add(main);
        Content = root;

        badgeTimer.Tick += (_, _) => SyncBadges();
        badgeTimer.Start();
        SyncBadges();

        var last = Enum.TryParse<Page>(Prefs.GetString(LastPageKey), out var p) ? p : Page.General;
        var first = !ProviderInfo.HasCredentials ? Page.Intelligence : !hookRunning() ? Page.Permissions : last;
        Select(first);
        Closed += (_, _) =>
        {
            badgeTimer.Stop();
            permissionTimer?.Stop();
            modelDownload?.Cancel();
            if (updaterHandler != null) Updater.Shared.Changed -= updaterHandler;
            CommandsPage.StopRecording();
        };
    }

    public void ShowIntelligence() => Select(Page.Intelligence);

    private Control SidebarRow(PageInfo info)
    {
        var glyph = AppTheme.Glyph(info.Glyph, 11, Brushes.White);
        var icon = new Border
        {
            Width = 22, Height = 22,
            CornerRadius = new CornerRadius(6),
            Background = AppTheme.Frozen(info.Tint),
            Child = glyph,
        };
        var title = AppTheme.Text(info.Title, 12.5);
        var badgeText = AppTheme.Text("Activé", 9.5, FontWeight.SemiBold, AppTheme.AccentBrush);
        var badge = new Border
        {
            Child = badgeText,
            Padding = new Thickness(5, 1, 5, 1.5),
            CornerRadius = new CornerRadius(100),
            Background = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.15)),
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var d = new DockPanel();
        icon.Margin = new Thickness(0, 0, 9, 0);
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(badge, Dock.Right);
        d.Children.Add(icon);
        d.Children.Add(badge);
        title.VerticalAlignment = VerticalAlignment.Center;
        d.Children.Add(title);
        var row = new SmoothBorder
        {
            Child = d,
            Padding = new Thickness(6, 4, 6, 4),
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent,
            Cursor = Ui.Hand,
        };
        row.OnClick(() => Select(info.Page));
        rows.Add((info, row, title, badge));
        return row;
    }

    /// « Activé » sur les fonctions allumées, « À faire » s'il manque une clé ou une autorisation.
    private void SyncBadges()
    {
        bool hook = hookRunning();
        foreach (var (info, _, _, b) in rows)
        {
            var t = (TextBlock)b.Child!;
            bool missing = info.Page switch
            {
                Page.Intelligence => !ProviderInfo.HasCredentials,
                Page.Permissions => !hook,
                _ => false,
            };
            bool on = info.Page switch
            {
                Page.Discretion => Prefs.Discreet,
                Page.Silent => Prefs.SilentEnabled,
                Page.Limits => Prefs.RateLimitEnabled,
                Page.Journal => Prefs.VerboseLog,
                _ => false,
            };
            if (missing)
            {
                t.Text = "À faire";
                t.Foreground = AppTheme.Frozen(AppTheme.Orange);
                b.Background = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Orange, 0.15));
            }
            else
            {
                t.Text = info.Page == Page.Journal ? "Détaillé" : "Activé";
                t.Foreground = AppTheme.AccentBrush;
                b.Background = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.15));
            }
            b.IsVisible = missing || on;
        }
    }

    private static string Fold(string s)
    {
        var d = s.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        return new string(d.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
    }

    private void Filter()
    {
        var words = Fold(search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (info, row, _, _) in rows)
        {
            var hay = Fold($"{info.Title} {info.Subtitle} {info.Keywords}");
            row.IsVisible = words.All(hay.Contains);
        }
        foreach (var (group, label) in groupLabels)
            label.IsVisible = rows.Any(r => r.Info.Group == group && r.Row.IsVisible);
        noResult.IsVisible = !rows.Any(r => r.Row.IsVisible);
    }

    private void Select(Page p)
    {
        current = p;
        Prefs.Set(LastPageKey, p.ToString());
        foreach (var (info, row, title, _) in rows)
        {
            bool on = info.Page == p;
            row.Background = on ? AppTheme.Fill(0.09) : Brushes.Transparent;
            title.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
        }
        var pi = Pages.First(x => x.Page == p);
        var icon = new Border
        {
            Width = 36, Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = AppTheme.Frozen(pi.Tint),
            Child = AppTheme.Glyph(pi.Glyph, 17, Brushes.White),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var texts = AppTheme.Column(2, AppTheme.Text(pi.Title, 19, FontWeight.SemiBold), AppTheme.Text(pi.Subtitle, 12, brush: AppTheme.SecondaryBrush, wrap: true));
        texts.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Clear();
        header.Children.Add(icon);
        header.Children.Add(texts);

        permissionTimer?.Stop();
        permissionTimer = null;
        rebuildPermissions = null;
        CommandsPage.StopRecording();
        if (updaterHandler != null) { Updater.Shared.Changed -= updaterHandler; updaterHandler = null; }
        page.Content = p switch
        {
            Page.General => General(),
            Page.Discretion => Discretion(),
            Page.Silent => Silent(),
            Page.Commands => new CommandsPage(this),
            Page.Intelligence => Intelligence(),
            Page.Agent => Agent(),
            Page.Limits => Limits(),
            Page.Permissions => Permissions(),
            Page.Updates => Updates(),
            _ => Journal(),
        };
        scroll.Offset = new Vector(0, 0);
    }

    /// Grise un bloc d'options tant que l'interrupteur principal est éteint.
    private static void Dim(Control e, bool on)
    {
        e.IsEnabled = on;
        e.Opacity = on ? 1 : 0.45;
    }

    // MARK: - Général

    private Control General()
    {
        var col = new Stack(Orientation.Vertical, 0);
        col.Children.Add(Form.Section("En bref", "Le déclencheur et tous les raccourcis se changent dans Raccourcis.",
            Form.IconLabel(AppTheme.Glyph(Icons.Keyboard, 16, AppTheme.SecondaryBrush), AppTheme.Column(3,
                AppTheme.Text($"Déclencheur : {KeyConfig.Shared.Trigger.Label}", 12.5, FontWeight.Medium),
                AppTheme.Text("Maintenir : parler   ·   Double appui : écrire   ·   Échap : fermer", 11.5, brush: AppTheme.SecondaryBrush)))));

        col.Children.Add(Form.Section("Quand tu appelles l'app", null,
            Form.ModeToggle(Icons.TextCursor, "Envoyer tout de suite le texte surligné", "Si du texte est surligné quand tu appelles l'app (double appui, ou maintien sans parler), il part directement à Claude, sans rien écrire.", PrefKey.AutoSendSelection),
            Form.ModeToggle(Icons.Attach, "Joindre la sélection du gestionnaire de fichiers", "Les fichiers ou le dossier sélectionnés dans le gestionnaire de fichiers (Fichiers, Dolphin…) sont joints à ta question. Tu peux aussi glisser des fichiers sur la bulle.", PrefKey.AttachExplorerSelection),
            Form.ModeToggle(Icons.Agent, "Bulle traversante", "La souris passe à travers la bulle : la page dessous ne voit jamais le curseur la quitter. Maintiens Maj pour cliquer sur la bulle.", PrefKey.ClickThrough),
            Form.ModeToggle(Icons.Camera, "Mode vidéo", "Plusieurs captures pendant que tu parles, pour suivre ce qui bouge à l'écran.", PrefKey.VideoMode)));

        col.Children.Add(Form.Section("Réponses", null,
            Form.ModeToggle(Icons.Globe, "Recherche web et API gratuites", "Actualité, météo, cours, Wikipédia… Claude ne cherche que si l'écran ne suffit pas (~0,01 $ par recherche web).", PrefKey.WebSearch),
            Form.ModeToggle(Icons.Hand, "Pointeur animé", "Claude montre les éléments dont il parle directement à l'écran.", PrefKey.Pointing),
            Form.ModeToggle(Icons.Speaker, "Lire les réponses à voix haute", "Jamais en mode discret.", PrefKey.SpeakAnswers),
            Form.Row(AppTheme.Text("Langue de la voix et de la dictée", 13), Form.Picker(Languages, Prefs.Language, v => Prefs.Set(PrefKey.Language, v)))));

        int[] dayChoices = [0, 1, 2, 3, 5, 7, 10, 14, 30];
        int days = Prefs.HistoryContextDays;
        if (!dayChoices.Contains(days)) dayChoices = dayChoices.Append(days).Order().ToArray();
        var daysPicker = Form.Picker(dayChoices.Select(d => (d.ToString(), d == 0 ? "Désactivé" : $"{d} jour{(d > 1 ? "s" : "")}")),
            days.ToString(), v => Prefs.HistoryContextDays = int.TryParse(v, out var d) ? d : 5);
        col.Children.Add(Form.Section("Mémoire des conversations",
            "Claude (et l'agent) peut relire tes conversations de cette période quand tu y fais référence (« avec ce que tu as fait dans la discussion précédente… »), et tu peux en reprendre une depuis l'Historique. Tout reste sur cet ordinateur ; rien en mode privé.",
            Form.Row(AppTheme.Text("Conversations passées accessibles", 13), daysPicker)));
        return col;
    }

    public static readonly (string, string)[] Languages =
    [
        ("fr-FR", "Français"), ("en-US", "English (US)"), ("en-GB", "English (UK)"),
        ("es-ES", "Español"), ("de-DE", "Deutsch"), ("it-IT", "Italiano"),
    ];

    // MARK: - Discrétion

    private Control Discretion()
    {
        var col = new Stack(Orientation.Vertical, 0);
        string[] visDetails =
        [
            "Aucun fond : seulement le texte, avec un léger halo pour rester lisible.",
            "Un voile à peine perceptible derrière le texte.",
            "Verre clair qui laisse deviner ce qu'il y a dessous.",
            "Verre dépoli, comme hors du mode discret, sans ombre.",
        ];
        var visNote = AppTheme.Text(visDetails[Prefs.DiscreetVisibility], 11.5, brush: AppTheme.SecondaryBrush, wrap: true);
        var visSeg = new Segmented([("0", "Invisible"), ("1", "Semi-invisible"), ("2", "Semi-visible"), ("3", "Visible")],
            Prefs.DiscreetVisibility.ToString());
        visSeg.Changed += v =>
        {
            Prefs.DiscreetVisibility = int.TryParse(v, out var n) ? n : 2;
            visNote.Text = visDetails[Prefs.DiscreetVisibility];
        };
        var visRow = AppTheme.Column(6, Form.Row(AppTheme.Text("Visibilité", 13), visSeg), visNote);
        visRow.Margin = new Thickness(50, 10, 14, 10);
        Dim(visRow, Prefs.Discreet);
        col.Children.Add(Form.Section("Bulle",
            "La bulle, le pointeur et le point de la question silencieuse sont masqués des captures que fait l'app, mais pas des partages d'écran : sous Linux, aucune fenêtre ne peut en être exclue.",
            Form.ModeToggle(Icons.Eye, "Mode discret", "Bulle réduite en verre transparent, sans animation, sans voix ni info-bulle. La réponse s'efface seule après 10 s.",
                PrefKey.Discreet, on => { Dim(visRow, on); SyncBadges(); }),
            visRow));
        col.Children.Add(Form.Section("Traces", null,
            Form.ModeToggle(Icons.EyeOff, "Mode privé", "Rien n'est enregistré : ni historique, ni mémoire de conversation.", PrefKey.PrivateMode)));
        return col;
    }

    // MARK: - Question silencieuse

    private Control Silent()
    {
        var col = new Stack(Orientation.Vertical, 0);
        var options = new Stack(Orientation.Vertical, 0);

        col.Children.Add(Form.Section(null, "Le raccourci se change dans Raccourcis. Échap annule tout.",
            Form.ModeToggle(Icons.Dot, "Activer la question silencieuse", "Désactivée par défaut. Seul un point de quelques pixels apparaît près du curseur.",
                PrefKey.SilentEnabled, on => { Dim(options, on); SyncBadges(); }),
            Form.Row(AppTheme.Text("Raccourci", 13), AppTheme.Text(Command.SilentAsk.ShortcutLabel() ?? "Aucun", 13, FontWeight.Medium, AppTheme.SecondaryBrush))));

        // 1. Question
        var question = new TextBox { Text = Prefs.GetString(PrefKey.SilentQuestion), AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinHeight = 30 };
        question.TextChanged += (_, _) => Prefs.Set(PrefKey.SilentQuestion, question.Text ?? "");
        options.Children.Add(Form.Section("1. La question envoyée avec ton écran", "Laisse vide pour la question par défaut.",
            Form.Placeholder(question, Prefs.SilentDefaultQuestion)));

        // 3. Réglages propres au mode choisi
        var speedSeg = new Segmented(Enum.GetValues<TypingSpeed>().Select(t => (((int)t).ToString(), t.Label())), ((int)Prefs.SilentTypingSpeed).ToString());
        speedSeg.Changed += v => Prefs.Set(PrefKey.SilentTypingSpeed, int.TryParse(v, out var n) ? n : 1);
        string[] styleDetails =
        [
            "Un voile à peine teinté sur la bonne réponse, sans contour.",
            "Un trait très fin sous la bonne réponse.",
            "Un point minuscule juste à gauche de la bonne réponse.",
        ];
        var styleNote = AppTheme.Text(styleDetails[Prefs.SilentHighlightStyle] + " Plus pâle encore en mode discret.", 11.5, brush: AppTheme.SecondaryBrush, wrap: true);
        var styleSeg = new Segmented([("0", "Voile"), ("1", "Soulignement"), ("2", "Point")], Prefs.SilentHighlightStyle.ToString());
        styleSeg.Changed += v =>
        {
            Prefs.Set(PrefKey.SilentHighlightStyle, int.TryParse(v, out var n) ? n : 0);
            styleNote.Text = styleDetails[Prefs.SilentHighlightStyle] + " Plus pâle encore en mode discret.";
        };
        var fontSeg = new Segmented([("0", "Manuscrite"), ("1", "Normale")], Prefs.SilentNoteHandwritten ? "0" : "1");
        fontSeg.Changed += v => Prefs.Set(PrefKey.SilentNoteFont, v == "0" ? 0 : 1);
        var strengthSeg = new Segmented([("0", "Pâle"), ("1", "Normale"), ("2", "Forte")], Prefs.SilentNoteStrength.ToString());
        strengthSeg.Changed += v => Prefs.Set(PrefKey.SilentNoteStrength, int.TryParse(v, out var n) ? n : 1);
        var styleRow = AppTheme.Column(6, Form.Row(AppTheme.Text("Indicateur", 13), styleSeg), styleNote);
        var fontRow = Form.Row(AppTheme.Text("Écriture", 13), fontSeg);
        var strengthRow = Form.Row(AppTheme.Text("Intensité", 13), strengthSeg);
        var speedRow = Form.Row(AppTheme.Text("Vitesse de frappe", 13), speedSeg);
        // Les contrôles sont créés une seule fois : on les détache de leur section précédente avant de les réutiliser.
        void Detach(params Control[] cs)
        {
            foreach (var c in cs) if (c.Parent is Panel parent) parent.Children.Remove(c);
        }
        var extra = new ContentControl();
        Control? Extra(SilentDelivery d)
        {
            Detach(styleRow, fontRow, strengthRow, speedRow);
            return d switch
            {
                SilentDelivery.Highlight => Form.Section($"3. Réglages de « {d.Label()} »", null, styleRow),
                SilentDelivery.Annotate => Form.Section($"3. Réglages de « {d.Label()} »",
                    "L'encre s'adapte au fond (bleu foncé sur fond clair, bleu pâle sur fond sombre). Un cran plus pâle en mode discret. Pour bien placer les réponses, préfère Sonnet ou Opus.",
                    fontRow, strengthRow),
                SilentDelivery.TypeOnClick => Form.Section($"3. Réglages de « {d.Label()} »", null, speedRow),
                _ => null,
            };
        }

        // 2. Mode de réponse : une ligne par mode, avec son explication.
        SilentDelivery[] order = [SilentDelivery.Hover, SilentDelivery.Highlight, SilentDelivery.Annotate, SilentDelivery.TypeOnClick, SilentDelivery.Copy, SilentDelivery.Agent];
        var radios = new List<(SilentDelivery D, Ellipse Dot, Ellipse Ring, TextBlock Title)>();
        void SyncDelivery()
        {
            var cur = Prefs.SilentDelivery;
            foreach (var (d, dot, ring, title) in radios)
            {
                bool on = d == cur;
                dot.Opacity = on ? 1 : 0;
                ring.Stroke = on ? AppTheme.AccentBrush : AppTheme.SecondaryBrush;
                title.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            }
            extra.Content = null;
            extra.Content = Extra(cur);
        }
        var deliveryRows = order.Select(d =>
        {
            var ring = new Ellipse { Width = 15, Height = 15, StrokeThickness = 1.5 };
            var dot = new Ellipse { Width = 7, Height = 7, Fill = AppTheme.AccentBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var radio = new Grid { Width = 15, Height = 15, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            radio.Children.Add(ring);
            radio.Children.Add(dot);
            var title = AppTheme.Text(d.Label(), 13);
            radios.Add((d, dot, ring, title));
            var detail = AppTheme.Text(d.Detail(), 11, brush: d == SilentDelivery.Agent ? AppTheme.Frozen(AppTheme.Orange) : AppTheme.SecondaryBrush, wrap: true);
            var rowContent = Form.IconLabel(radio, AppTheme.Column(2, title, detail), 10);
            radio.VerticalAlignment = VerticalAlignment.Top;
            var row = new Border { Child = rowContent, Background = Brushes.Transparent, Cursor = Ui.Hand };
            row.OnClick(() => { Prefs.Set(PrefKey.SilentDelivery, (int)d); SyncDelivery(); });
            return (Control)row;
        }).ToArray();
        options.Children.Add(Form.Section("2. Comment tu reçois la réponse", null, deliveryRows));
        options.Children.Add(extra);
        SyncDelivery();

        // Légende du point
        Control Legend(string glyph, string text, IBrush? brush = null)
        {
            // ◌ ● ○ viennent d'une police normale ; les autres sont des icônes.
            var g = glyph[0] < '' ? AppTheme.Text(glyph, 12, FontWeight.Bold, brush ?? AppTheme.AccentBrush) : AppTheme.Glyph(glyph, 10, brush ?? AppTheme.AccentBrush);
            g.Width = 24;
            g.TextAlignment = TextAlignment.Center;
            return Form.IconLabel(g, AppTheme.Text(text, 12, wrap: true), 10);
        }
        options.Children.Add(Form.Section("Lire le point", null,
            Legend("◌", "Le point pulse : Claude réfléchit."),
            Legend("●", "Point plein : la réponse est prête (survole-le, ou regarde l'écran)."),
            Legend("○", "Cercle vide : clique dans un champ pour que la réponse s'y écrive."),
            Legend(Icons.Check, "Coche : c'est écrit ou fait, le point s'efface."),
            Legend(Icons.Close, "Petite croix : échec (détails dans Journal).", AppTheme.Frozen(AppTheme.Red))));

        Dim(options, Prefs.SilentEnabled);
        col.Children.Add(options);
        return col;
    }

    // MARK: - Mode Agent

    private Control Agent()
    {
        var col = new Stack(Orientation.Vertical, 0);
        var fastRow = Form.Toggle("Mode rapide", PrefKey.AgentFast, "Opus 5.5 répond jusqu'à 2,5× plus vite. Coût de l'agent doublé (8 $ / 40 $ par million de tokens).");
        void SyncFast() => fastRow.IsVisible = Prefs.AgentModel == ModelChoice.Opus;
        var modelPicker = Form.Picker(Enum.GetValues<ModelChoice>().Select(m => (m.Id(), m.Label())), Prefs.AgentModel.Id(),
            v => { Prefs.Set(PrefKey.AgentModel, v); SyncFast(); });
        SyncFast();
        col.Children.Add(Form.Section("Modèle", null, Form.Row(AppTheme.Text("Modèle de l'agent", 13), modelPicker), fastRow));

        var confirmNote = AppTheme.Text("", 11.5, wrap: true);
        void SyncConfirm()
        {
            bool c = Prefs.AgentConfirm;
            confirmNote.Text = c ? $"Tu valides chaque clic ou frappe ({Command.ApproveAction.ShortcutLabel() ?? "Entrée"} pour autoriser)."
                : "L'agent agit librement, sans rien demander. Il s'arrête quand même avant un paiement, un envoi de message, une suppression ou un mot de passe. Échap l'arrête à tout moment.";
            confirmNote.Foreground = c ? AppTheme.SecondaryBrush : AppTheme.Frozen(AppTheme.Orange);
        }
        var seg = new Segmented([("ask", "Demander"), ("auto", "Automatique")], Prefs.AgentConfirm ? "ask" : "auto");
        seg.Changed += v => { Prefs.AgentConfirm = v == "ask"; SyncConfirm(); };
        SyncConfirm();
        col.Children.Add(Form.Section("Contrôle",
            "Active-le avec le bouton « souris » de la barre. Échap l'arrête à tout moment. Sous Wayland, il faut l'accès au clavier et à la souris (Autorisations).",
            Form.Row(AppTheme.Text("Actions de l'agent", 13), seg),
            confirmNote));
        return col;
    }

    // MARK: - Mises à jour

    private Control Updates()
    {
        var col = new Stack(Orientation.Vertical, 0);
        var status = AppTheme.Text("", 11.5, brush: AppTheme.SecondaryBrush, wrap: true);
        var checkBtn = Form.Button("Rechercher maintenant", async () => await Updater.Shared.Check(true));
        void SyncUpdate()
        {
            status.Text = Updater.Shared.Status;
            status.IsVisible = Updater.Shared.Status.Length > 0;
            checkBtn.IsEnabled = !Updater.Shared.Busy;
        }
        updaterHandler = () => Dispatcher.UIThread.Post(SyncUpdate);
        Updater.Shared.Changed += updaterHandler;
        SyncUpdate();
        col.Children.Add(Form.Section(null, null,
            Form.Row(AppTheme.Column(2, AppTheme.Text($"Version {Updater.CurrentVersion}", 13, FontWeight.Medium), status), checkBtn),
            Form.Toggle("Rechercher automatiquement (toutes les 6 h)", PrefKey.AutoUpdate)));

        var repo = new TextBox { Text = Prefs.UpdateRepo, MinWidth = 260 };
        repo.TextChanged += (_, _) => Prefs.Set(PrefKey.UpdateRepo, (repo.Text ?? "").Trim());
        col.Children.Add(Form.Section("Source",
            "Les nouvelles versions sont publiées dans les Releases de ce dépôt, avec l'application Linux. Elles ne sont téléchargées que depuis ce dépôt, en HTTPS, et vérifiées avant installation.",
            Form.Row(AppTheme.Text("Dépôt GitHub", 13), Form.Placeholder(repo, "propriétaire/intelligent-cursor"))));
        return col;
    }

    // MARK: - Journal

    private Control Journal()
    {
        var col = new Stack(Orientation.Vertical, 12);
        var box = new TextBox
        {
            IsReadOnly = true,
            FontFamily = AppTheme.MonoFont,
            FontSize = 11,
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = true,
            Height = 380,
            Padding = new Thickness(8),
            Background = AppTheme.Fill(0.045),
            BorderBrush = AppTheme.Fill(0.08),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(box, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        bool errorsOnly = false;
        var filter = new Segmented([("all", "Tout"), ("err", "Erreurs")], "all");
        void Reload()
        {
            var lines = Log.Read().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0);
            if (errorsOnly) lines = lines.Where(l => l.Contains("[ERREUR]") || l.Contains("[PLANTAGE]") || l.Contains("[FATAL]"));
            var kept = lines.TakeLast(2000).ToList();
            box.Text = kept.Count == 0 ? (errorsOnly ? "Aucune erreur." : "Le journal est vide.") : string.Join(Environment.NewLine, kept);
            box.CaretIndex = box.Text.Length;
        }
        filter.Changed += v => { errorsOnly = v == "err"; Reload(); };

        var export = Form.Button("Exporter…", () => Diagnostics.Export(this, hookRunning()), accent: true);
        Button? copy = null;
        copy = Form.Button("Copier", async () =>
        {
            ClipboardHelper.SetText(Diagnostics.Header(hookRunning()) + Log.Read());
            copy!.Content = "Copié";
            await Task.Delay(1500);
            copy.Content = "Copier";
        });
        var refresh = Form.Button("Actualiser", Reload);
        var folder = Form.Button("Ouvrir le dossier", () => Form.Open(Log.Dir));
        // Effacement en deux temps (pas de boîte de dialogue modale).
        Button? clear = null;
        bool armed = false;
        clear = Form.Button("Effacer", async () =>
        {
            if (!armed)
            {
                armed = true;
                clear!.Content = "Confirmer l'effacement";
                clear.Foreground = AppTheme.Frozen(AppTheme.Red);
                await Task.Delay(4000);
                if (armed) { armed = false; clear.Content = "Effacer"; clear.ClearValue(Button.ForegroundProperty); }
                return;
            }
            armed = false;
            clear!.Content = "Effacer";
            clear.ClearValue(Button.ForegroundProperty);
            Log.Clear();
            Reload();
        });
        var actions = new DockPanel();
        var right = AppTheme.Row(8, folder, clear);
        DockPanel.SetDock(right, Dock.Right);
        actions.Children.Add(right);
        actions.Children.Add(AppTheme.Row(8, export, copy, refresh));
        col.Children.Add(actions);

        var verbose = new Switch(Prefs.VerboseLog);
        verbose.Toggled += on => { Prefs.Set(PrefKey.VerboseLog, on); SyncBadges(); };
        verbose.Tip("Ajoute chaque requête à l'API et chaque capture d'écran. Désactivé par défaut.");
        filter.HorizontalAlignment = HorizontalAlignment.Left;
        var filterRow = Form.Row(filter, AppTheme.Row(8, AppTheme.Text("Journal détaillé", 12.5), verbose));
        filterRow.Margin = new Thickness(0);
        col.Children.Add(filterRow);

        col.Children.Add(box);
        col.Children.Add(Form.Footer("Si l'app ne marche pas comme prévu, clique sur Exporter… et envoie le fichier. Il contient la version, les autorisations, les réglages principaux et les événements récents ; jamais ta clé API, tes questions, les réponses ni ce que tu tapes. Pour plus de détails, active « Journal détaillé », reproduis le problème, puis exporte."));
        Reload();
        return col;
    }

    // MARK: - Intelligence

    private static readonly (string, string)[] Presets =
    [
        ("Réponse seule", "Réponds uniquement par la réponse, sans introduction ni explication."),
        ("Montre-moi seulement", "N'écris aucun texte : montre-moi seulement l'élément à l'écran avec le pointeur."),
        ("Étapes", "Donne des étapes numérotées, une seule action par étape, et montre chaque élément à l'écran."),
        ("Pédagogue", "Explique simplement, comme à un débutant, en une ou deux phrases."),
    ];

    private Control Intelligence()
    {
        var col = new Stack(Orientation.Vertical, 0);

        // Fournisseur : Claude (toutes les fonctions) ou une API compatible OpenAI.
        var holder = new ContentControl();
        void ShowProvider(Provider p) => holder.Content = ProviderPanel(p);
        var picker = Form.Picker(ProviderInfo.All.Select(p => (p.Id(), p.Label())), ProviderInfo.Current.Id(), v =>
        {
            ProviderInfo.Current = ProviderInfo.FromId(v);
            ShowProvider(ProviderInfo.Current);
            SyncBadges();
        });
        picker.MinWidth = 260;
        col.Children.Add(Form.Section("Fournisseur",
            "Claude a toutes les fonctions. Les autres répondent à tes questions et voient ton écran si le modèle lit les images ; la recherche web et le mode Agent restent avec Claude (clé Anthropic).",
            Form.Row(AppTheme.Text("Répondre avec", 13), picker)));
        col.Children.Add(holder);
        ShowProvider(ProviderInfo.Current);

        col.Children.Add(Form.Section("Style des réponses",
            "Aussi accessible avec le bouton « crayon » de la barre, le menu de l'icône, et l'action rapide « Humaniser » pour réécrire un texte sélectionné.",
            Form.ModeToggle(Icons.Scribble, "Humanize", "2 ou 3 phrases, naturelles et humaines, un peu générales et approximatives, comme écrites rapidement, mais toujours correctes. Pas de liste, pas de jargon, pas de tournures d'IA.", PrefKey.Humanize)));

        // Instructions personnalisées
        var custom = new TextBox
        {
            Text = Prefs.CustomInstructions,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 90,
        };
        var chips = new List<(Chip, string)>();
        var clear = Form.Link("Effacer", () => custom.Text = "", 12);
        clear.VerticalAlignment = VerticalAlignment.Center;
        void SyncChips()
        {
            foreach (var (c, v) in chips) c.SetSelected(custom.Text == v);
            clear.IsVisible = (custom.Text ?? "").Length > 0;
        }
        custom.TextChanged += (_, _) => { Prefs.Set(PrefKey.CustomInstructions, custom.Text ?? ""); SyncChips(); };
        var chipRow = new WrapPanel();
        foreach (var (title, text) in Presets)
        {
            var t = text;
            var c = new Chip(title, () => custom.Text = t) { Margin = new Thickness(0, 0, 6, 6) };
            chips.Add((c, t));
            chipRow.Children.Add(c);
        }
        clear.Margin = new Thickness(4, 0, 0, 6);
        chipRow.Children.Add(clear);
        SyncChips();
        col.Children.Add(Form.Section("Instructions personnalisées", "Appliquées à chaque question, avant le style par défaut.",
            Form.Placeholder(custom, "Ex. : Réponds uniquement par la réponse, sans explication."), chipRow));

        return col;
    }

    // MARK: - Limite d'appels

    private Control Limits()
    {
        var col = new Stack(Orientation.Vertical, 0);
        string[] unitNames = ["secondes", "minutes", "heures"];
        var settings = new Stack(Orientation.Vertical, 0);
        var summary = AppTheme.Text("", 11, brush: AppTheme.SecondaryBrush, wrap: true);
        void SyncSummary()
        {
            if (!Prefs.RateLimitEnabled) { summary.Text = "Désactivée par défaut : aucune limite."; return; }
            int c = Prefs.RateLimitCount, p = Prefs.RateLimitPeriod, g = Prefs.RateLimitMinGap;
            string unit = unitNames[Prefs.RateLimitUnit];
            string per = p == 1 ? "par " + unit.TrimEnd('s') : $"toutes les {p} {unit}";
            summary.Text = $"{c} appel{(c > 1 ? "s" : "")} {per}" + (g > 0 ? $", au moins {g} s entre deux." : ".");
        }
        var toggleIcon = AppTheme.Glyph(Icons.Clock, 16);
        toggleIcon.Width = 24;
        var sw = new Switch(Prefs.RateLimitEnabled);
        void Paint(bool on) => toggleIcon.Foreground = on ? AppTheme.AccentBrush : AppTheme.SecondaryBrush;
        Paint(sw.IsOn);
        sw.Toggled += on => { Prefs.Set(PrefKey.RateLimitEnabled, on); Paint(on); Dim(settings, on); SyncSummary(); SyncBadges(); };
        col.Children.Add(Form.Section(null,
            "Au-delà de la limite, la demande suivante attend qu'une place se libère au lieu d'échouer. Compte tout : questions, recherches, chaque étape de l'agent et les tâches en arrière-plan.",
            Form.Row(Form.IconLabel(toggleIcon, AppTheme.Column(2, AppTheme.Text("Limiter les appels à l'API", 13), summary)), sw)));

        var countBox = Form.NumberBox(Prefs.RateLimitCount, 1, 10_000, n => { Prefs.RateLimitCount = n; SyncSummary(); });
        var periodBox = Form.NumberBox(Prefs.RateLimitPeriod, 1, 999, n => { Prefs.RateLimitPeriod = n; SyncSummary(); }, 52);
        var unitPicker = Form.Picker([("0", "secondes"), ("1", "minutes"), ("2", "heures")], Prefs.RateLimitUnit.ToString(),
            v => { Prefs.RateLimitUnit = int.TryParse(v, out var u) ? u : 1; SyncSummary(); });
        unitPicker.MinWidth = 120;
        var gapBox = Form.NumberBox(Prefs.RateLimitMinGap, 0, 3600, n => { Prefs.RateLimitMinGap = n; SyncSummary(); }, 52);
        var presetRow = new WrapPanel();
        foreach (var (title, c, p, u, g) in new[] { ("Prudent", 5, 1, 1, 3), ("Normal", 20, 1, 1, 0), ("Large", 200, 1, 2, 0) })
        {
            var chip = new Chip(title, () =>
            {
                countBox.Text = c.ToString(); periodBox.Text = p.ToString(); gapBox.Text = g.ToString();
                Prefs.RateLimitCount = c; Prefs.RateLimitPeriod = p; Prefs.RateLimitMinGap = g;
                Prefs.RateLimitUnit = u;
                unitPicker.SelectedIndex = u;
                SyncSummary();
            }) { Margin = new Thickness(0, 0, 6, 0) };
            presetRow.Children.Add(chip);
        }
        SyncSummary();
        settings.Children.Add(Form.Section("Réglage", null,
            presetRow,
            Form.Row(AppTheme.Text("Au maximum", 13), AppTheme.Row(8, countBox, AppTheme.Text("appels", 13))),
            Form.Row(AppTheme.Text("Par période de", 13), AppTheme.Row(8, periodBox, unitPicker)),
            Form.Row(AppTheme.Text("Écart minimal entre deux appels", 13), AppTheme.Row(8, gapBox, AppTheme.Text("s", 13)))));
        Dim(settings, Prefs.RateLimitEnabled);
        col.Children.Add(settings);
        return col;
    }

    /// Clé, adresse et modèle du fournisseur choisi.
    private Control ProviderPanel(Provider p)
    {
        var col = new Stack(Orientation.Vertical, 0);
        col.Children.Add(Form.Section(p.NeedsKey() ? $"Clé API {p.ShortName()}" : "Clé API (facultative)", null, KeyRows(p, SyncBadges)));

        if (p == Provider.Anthropic)
        {
            var effort = new Segmented([("low", "Rapide"), ("medium", "Équilibrée"), ("high", "Approfondie")], Prefs.Effort);
            effort.Changed += v => Prefs.Set(PrefKey.Effort, v);
            col.Children.Add(Form.Section("Modèle", null,
                Form.Row(AppTheme.Text("Modèle", 13), Form.Picker(Enum.GetValues<ModelChoice>().Select(m => (m.Id(), m.Label())), Prefs.Model.Id(), v => Prefs.Set(PrefKey.Model, v))),
                Form.Row(AppTheme.Text("Réflexion", 13), effort)));
            return col;
        }

        // Adresse de l'API compatible OpenAI
        var url = new TextBox { Text = p.Url(), MinWidth = 300, VerticalContentAlignment = VerticalAlignment.Center, IsReadOnly = !p.EditableUrl() };
        url.TextChanged += (_, _) => { if (p.EditableUrl()) p.SetUrl(url.Text ?? ""); };
        var urlRow = Form.Row(AppTheme.Text("Adresse", 13), p.EditableUrl() ? Form.Placeholder(url, "https://…/v1") : url);

        // Modèle : saisie libre, avec la liste du fournisseur en suggestions.
        var suggestions = new List<string>();
        if (p.DefaultModel() is { Length: > 0 } suggestion) suggestions.Add(suggestion);
        var model = new AutoCompleteBox
        {
            MinWidth = 240,
            Text = p.Model(),
            ItemsSource = suggestions,
            FilterMode = AutoCompleteFilterMode.ContainsOrdinal,
            MinimumPrefixLength = 0,
            Watermark = p.DefaultModel(),
        };
        model.TextChanged += (_, _) => p.SetModel(model.Text ?? "");
        var status = AppTheme.Text("", 11.5, brush: AppTheme.SecondaryBrush, wrap: true);
        status.IsVisible = false;
        Button? load = null;
        load = Form.Button("Charger la liste", async () =>
        {
            load!.IsEnabled = false;
            status.IsVisible = true;
            status.Text = "Chargement des modèles…";
            try
            {
                var list = await CompatClient.ListModels(p, p.Key());
                var current = model.Text;
                model.ItemsSource = list.ToList();
                model.Text = current;
                status.Text = list.Count == 0
                    ? "Le fournisseur n'a renvoyé aucun modèle."
                    : $"{list.Count} modèles : ouvre la liste, choisis-en un qui lit les images (vision), puis clique sur Tester.";
                if (list.Count > 0) { model.Focus(); model.IsDropDownOpen = true; }
            }
            catch (Exception e) { status.Text = e is ProviderException ? e.Message : $"Impossible de charger la liste : {e.Message}"; }
            finally { load.IsEnabled = true; }
        });
        Button? test = null;
        test = Form.Button("Tester", async () =>
        {
            test!.IsEnabled = false;
            status.IsVisible = true;
            status.Text = "Test du modèle…";
            try
            {
                var (_, message) = await CompatClient.TestModel(p, model.Text ?? "");
                status.Text = message;
            }
            catch (Exception e) { status.Text = $"Test impossible : {e.Message}"; }
            finally { test.IsEnabled = true; }
        });
        var modelRow = Form.Row(AppTheme.Text("Modèle", 13), AppTheme.Row(8, model, load, test));

        string footer = p switch
        {
            Provider.Local => "Ollama : installe-le puis télécharge un modèle qui lit les images (ex. « ollama pull gemma3 »). LM Studio : adresse http://localhost:1234/v1. Tout reste sur ton ordinateur.",
            Provider.Custom => "N'importe quel serveur compatible OpenAI (/v1/chat/completions) : vLLM, LocalAI, Azure OpenAI, un proxy d'entreprise…",
            Provider.DeepSeek => "Les modèles DeepSeek ne lisent pas les images : ils répondent sans voir ton écran.",
            _ => "Choisis un modèle qui lit les images (vision) pour qu'il voie ton écran ; sinon il répond sans la capture.",
        };
        col.Children.Add(Form.Section("Modèle", footer, urlRow, modelRow, status));
        return col;
    }

    /// Champ de clé chiffrée avec Coller / Enregistrer et l'état.
    private static Control[] KeyRows(Provider p, Action saved)
    {
        var key = new TextBox { Text = p.Key() ?? "", PasswordChar = '•', MinWidth = 260, VerticalContentAlignment = VerticalAlignment.Center };
        var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        var keyStatus = AppTheme.Text("", 11.5, brush: AppTheme.SecondaryBrush);
        void SyncKey()
        {
            bool stored = p.Key() != null;
            dot.Fill = AppTheme.Frozen(stored || !p.NeedsKey() ? AppTheme.Green : AppTheme.Orange);
            keyStatus.Text = stored ? "Clé enregistrée (chiffrée pour ton compte sur cet ordinateur)"
                : p.NeedsKey() ? "Colle ta clé puis clique sur Enregistrer" : "Pas de clé nécessaire pour un serveur local";
        }
        Button? save = null;
        async void Save()
        {
            var k = (key.Text ?? "").Trim();
            if (k.Length == 0 && p.NeedsKey()) return;
            p.SaveKey(k);
            SyncKey();
            saved();
            if (save == null) return;
            save.Content = "Enregistrée";
            await Task.Delay(1500);
            save.Content = "Enregistrer";
        }
        save = Form.Button("Enregistrer", Save, accent: true);
        key.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); };
        var paste = Form.Button("Coller", () =>
        {
            if (ClipboardHelper.GetText() is string s) key.Text = s.Trim();
        });
        paste.Tip("Coller depuis le presse-papiers");
        var keyRow = new DockPanel();
        var keyButtons = AppTheme.Row(8, paste, save);
        keyButtons.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(keyButtons, Dock.Right);
        keyRow.Children.Add(keyButtons);
        keyRow.Children.Add(key);
        Control? link = p.KeyUrl() is string u
            ? Form.Link(p == Provider.Local ? "Télécharger Ollama" : "Créer une clé", () => Form.Open(u))
            : null;
        var statusRow = Form.Row(AppTheme.Row(6, dot, keyStatus), link);
        SyncKey();
        return [keyRow, statusRow];
    }

    // MARK: - Autorisations

    private Control Permissions()
    {
        var holder = new ContentControl();
        string? last = null;
        void Build(bool force)
        {
            bool hook = hookRunning();
            bool wayland = Os.IsWayland;
            bool canRead = LinuxSetup.CanReadInput, canInject = LinuxSetup.CanInject;
            var recorder = LinuxSetup.RecorderTool;
            var speaker = LinuxSetup.SpeakerTool;
            var shot = LinuxSetup.ScreenshotMethod;
            var size = SpeechModel.Current;
            bool installed = SpeechModel.IsInstalled(size);
            var lang = Prefs.Language;
            var sig = $"{hook}{wayland}{canRead}{canInject}{recorder}{speaker}{shot}{size}{installed}{lang}{modelProgress}{inputNote}{screenshotNote}{modelDownload != null}";
            if (!force && sig == last) return;
            last = sig;
            var langName = Languages.FirstOrDefault(l => l.Item1 == lang).Item2 ?? lang;

            var items = new List<Control>
            {
                PermissionRow(Icons.Keyboard, "Raccourci clavier global",
                    $"Déclencheur : {KeyConfig.Shared.Trigger.Label} · " + (wayland ? "sous Wayland, il faut l'accès au clavier (ci-dessous)" : "lecture du clavier X11"),
                    hook, Form.Button("Réessayer", retryHook)),
            };

            if (wayland || !canRead)
            {
                Button? configure = null;
                configure = Form.Button("Configurer…", async () =>
                {
                    configure!.IsEnabled = false;
                    try
                    {
                        bool ok = await LinuxSetup.ConfigureInputAccessAsync();
                        inputNote = ok ? "Déconnecte-toi puis reconnecte-toi pour l'appliquer." : "Configuration annulée ou impossible (détails dans Journal).";
                    }
                    catch (Exception e) { inputNote = $"Impossible : {e.Message}"; Log.Error("Accès au clavier", e); }
                    Build(true);
                });
                var detail = "Pour le raccourci et le mode Agent sous Wayland : ajoute ton compte au groupe input (mot de passe administrateur), puis déconnecte-toi et reconnecte-toi. "
                    + "Sans cela, tu peux créer un raccourci clavier dans les paramètres du bureau qui lance « intelligent-cursor --tap » (barre) ou « intelligent-cursor --listen » (parler).";
                if (inputNote != null) detail += "\n" + inputNote;
                items.Add(PermissionRow(Icons.Agent, "Accès au clavier et à la souris (Wayland)", detail, canRead && canInject, configure));
            }

            Button? test = null;
            test = Form.Button("Tester", async () =>
            {
                test!.IsEnabled = false;
                try
                {
                    var error = await LinuxSetup.TestScreenshotAsync();
                    screenshotNote = error == null ? "Capture réussie." : $"Échec : {error}";
                }
                catch (Exception e) { screenshotNote = $"Échec : {e.Message}"; }
                Build(true);
            });
            var shotDetail = shot != null ? $"Méthode : {shot}" : "Installe grim (wlroots) ou utilise le portail du bureau";
            if (screenshotNote != null) shotDetail += "\n" + screenshotNote;
            items.Add(PermissionRow(Icons.Camera, "Capture de l'écran", shotDetail, shot != null && screenshotNote == null, test, showOkAction: true));

            items.Add(PermissionRow(Icons.Mic, "Micro",
                recorder != null ? $"Enregistrement via {recorder}" : "Installe pipewire-utils (pw-record) ou pulseaudio-utils (parecord)",
                recorder != null, null));

            // Reconnaissance vocale : choix et téléchargement du modèle Whisper.
            var modelPicker = Form.Picker(SpeechModel.Sizes.Select(s => (s, SpeechModel.Label(s))), size, v =>
            {
                SpeechModel.Current = v;
                Build(true);
            });
            modelPicker.MinWidth = 200;
            modelPicker.IsEnabled = modelDownload == null;
            Control action;
            if (modelDownload != null)
            {
                action = AppTheme.Row(8, AppTheme.Text(modelProgress ?? "…", 12, brush: AppTheme.SecondaryBrush),
                    Form.Button("Annuler", () => modelDownload?.Cancel()));
            }
            else if (!installed)
            {
                action = Form.Button("Télécharger", () => Download(SpeechModel.Current), accent: true);
            }
            else action = AppTheme.Row(6, AppTheme.Glyph(Icons.CheckCircle, 16, AppTheme.Frozen(AppTheme.Green)), AppTheme.Text("Installé", 12, brush: AppTheme.SecondaryBrush));
            if (action is Panel ap) foreach (var c in ap.Children) c.VerticalAlignment = VerticalAlignment.Center;
            action.VerticalAlignment = VerticalAlignment.Center;
            var speechDetail = $"Whisper, sur cet ordinateur : rien n'est envoyé. Langue : {langName}";
            if (modelProgress != null && modelDownload == null) speechDetail += "\n" + modelProgress;
            var g = AppTheme.Glyph(Icons.Translate, 15);
            g.Width = 24;
            var left = Form.IconLabel(g, AppTheme.Column(6, Form.Labeled("Reconnaissance vocale (hors ligne)", speechDetail), modelPicker));
            modelPicker.HorizontalAlignment = HorizontalAlignment.Left;
            items.Add(Form.Row(left, action));

            items.Add(PermissionRow(Icons.Speaker, "Lecture à voix haute",
                speaker ?? "Installe speech-dispatcher (spd-say) ou espeak-ng", speaker != null, null));

            holder.Content = Form.Section(null,
                $"Sous Linux, aucune fenêtre ne peut être cachée des partages d'écran : en visio, la bulle et le point sont visibles. Session : {LinuxSetup.SessionLabel}.",
                items.ToArray());
        }

        async void Download(string size)
        {
            if (modelDownload != null) return;
            var cts = new CancellationTokenSource();
            modelDownload = cts;
            modelProgress = "0 %";
            Build(true);
            var progress = new Progress<double>(v =>
            {
                var text = $"{Math.Clamp(v, 0, 1) * 100:0} %";
                if (text == modelProgress) return;
                modelProgress = text;
                rebuildPermissions?.Invoke();
            });
            try
            {
                await SpeechModel.DownloadAsync(size, progress, cts.Token);
                modelProgress = null;
            }
            catch (OperationCanceledException) { modelProgress = "Téléchargement annulé."; }
            catch (Exception e)
            {
                modelProgress = $"Téléchargement impossible : {e.Message}";
                Log.Error("Modèle de reconnaissance vocale", e);
            }
            finally
            {
                modelDownload = null;
                cts.Dispose();
                rebuildPermissions?.Invoke();
            }
        }

        rebuildPermissions = () => Build(true);
        Build(true);
        permissionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        permissionTimer.Tick += (_, _) => Build(false);
        permissionTimer.Start();
        return holder;
    }

    /// Ligne d'autorisation : icône, titre, détail, et à droite « Autorisé » ou le bouton pour corriger.
    private static Control PermissionRow(string glyph, string title, string detail, bool ok, Control? action, bool showOkAction = false)
    {
        var g = AppTheme.Glyph(glyph, 15);
        g.Width = 24;
        var left = Form.IconLabel(g, Form.Labeled(title, detail));
        var status = ok
            ? AppTheme.Row(6, AppTheme.Glyph(Icons.CheckCircle, 16, AppTheme.Frozen(AppTheme.Green)), AppTheme.Text("OK", 12, brush: AppTheme.SecondaryBrush))
            : AppTheme.Row(6, new Ellipse { Width = 8, Height = 8, Fill = AppTheme.Frozen(AppTheme.Orange), VerticalAlignment = VerticalAlignment.Center },
                AppTheme.Text("À faire", 12, brush: AppTheme.SecondaryBrush));
        Control right = action == null ? status
            : ok && !showOkAction ? status
            : ok ? AppTheme.Row(10, status, action)
            : AppTheme.Row(10, status, action);
        foreach (var c in ((Panel)right).Children) c.VerticalAlignment = VerticalAlignment.Center;
        return Form.Row(left, right);
    }
}
