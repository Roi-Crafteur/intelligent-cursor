using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace IntelligentCursor;

/// Réglages : Général, Commandes, Intelligence, Autorisations.
internal sealed class SettingsWindow : Window
{
    private enum Tab { General, Commands, Intelligence, Permissions }

    private readonly ContentControl page = new();
    private readonly List<(Tab Tab, Border Pill, TextBlock Glyph, TextBlock Label)> pills = new();
    private readonly Func<bool> hookRunning;
    private readonly Action retryHook;
    private Tab tab;
    private DispatcherTimer? permissionTimer;
    private Action? updaterHandler;

    public SettingsWindow(Func<bool> hookRunning, Action retryHook)
    {
        this.hookRunning = hookRunning;
        this.retryHook = retryHook;
        Title = "Intelligent Cursor — Réglages";
        Width = 600;
        Height = 700;
        MinWidth = 520;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Form.StyleWindow(this);
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/AppIcon.png")); } catch { }

        var header = Theme.Row(14, new Orb(34) { Speed = 0.12 }, Theme.Column(2,
            Theme.Text("Intelligent Cursor", 18, FontWeights.SemiBold),
            Theme.Text("Ton écran, une question, une réponse.", 12, brush: Theme.SecondaryBrush)));
        foreach (FrameworkElement c in header.Children) c.VerticalAlignment = VerticalAlignment.Center;
        header.Margin = new Thickness(26, 22, 26, 14);

        var tabs = new Stack(Orientation.Horizontal, 4) { Margin = new Thickness(20, 0, 20, 10) };
        foreach (var (t, title, glyph) in new[]
                 {
                     (Tab.General, "Général", Icons.Settings), (Tab.Commands, "Commandes", Icons.Keyboard),
                     (Tab.Intelligence, "Intelligence", Icons.Sparkle), (Tab.Permissions, "Autorisations", Icons.Lock),
                 })
        {
            var g = Theme.Glyph(glyph, 12);
            var l = Theme.Text(title, 12.5, FontWeights.Medium);
            var p = new SmoothBorder { Child = Theme.Row(6, g, l), Padding = new Thickness(12, 6, 12, 6), CornerRadius = new CornerRadius(100), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var tt = t;
            p.MouseLeftButtonUp += (_, _) => Select(tt);
            pills.Add((t, p, g, l));
            tabs.Children.Add(p);
        }

        var scroll = new SmoothScrollViewer
        {
            Content = page,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(22, 14, 22, 10),
        };
        var root = new DockPanel();
        var top = Theme.Column(0, header, tabs, new Border { Height = 1, Background = Theme.Fill(0.08) });
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(scroll);
        Content = root;

        var first = !ProviderInfo.HasCredentials ? Tab.Intelligence : !hookRunning() ? Tab.Permissions : Tab.General;
        Select(first);
        Closed += (_, _) =>
        {
            permissionTimer?.Stop();
            if (updaterHandler != null) Updater.Shared.Changed -= updaterHandler;
            CommandsPage.StopRecording();
        };
    }

    public void ShowIntelligence() => Select(Tab.Intelligence);

    private void Select(Tab t)
    {
        tab = t;
        foreach (var (pt, pill, g, l) in pills)
        {
            bool on = pt == t;
            pill.Background = on ? Theme.Fill(0.09) : Brushes.Transparent;
            g.Foreground = l.Foreground = on ? Theme.PrimaryBrush : Theme.SecondaryBrush;
        }
        permissionTimer?.Stop();
        CommandsPage.StopRecording();
        if (updaterHandler != null) { Updater.Shared.Changed -= updaterHandler; updaterHandler = null; }
        page.Content = t switch
        {
            Tab.General => General(),
            Tab.Commands => new CommandsPage(this),
            Tab.Intelligence => Intelligence(),
            _ => Permissions(),
        };
    }

    // MARK: - Général

    private FrameworkElement General()
    {
        var col = new Stack(Orientation.Vertical, 0);
        // Visibilité en mode discret (4 niveaux).
        string[] visDetails =
        [
            "Aucun fond : seulement le texte, avec un léger halo pour rester lisible.",
            "Un voile à peine perceptible derrière le texte.",
            "Verre clair qui prend la couleur de ce qu'il y a dessous.",
            "Verre dépoli, comme hors du mode discret, sans ombre.",
        ];
        var visNote = Theme.Text(visDetails[Prefs.DiscreetVisibility], 11.5, brush: Theme.SecondaryBrush, wrap: true);
        var visSeg = new Segmented([("0", "Invisible"), ("1", "Semi-invisible"), ("2", "Semi-visible"), ("3", "Visible")],
            Prefs.DiscreetVisibility.ToString());
        visSeg.Changed += v =>
        {
            Prefs.DiscreetVisibility = int.TryParse(v, out var n) ? n : 2;
            visNote.Text = visDetails[Prefs.DiscreetVisibility];
        };
        var visRow = Theme.Column(6, Form.Row(Theme.Text("Visibilité en mode discret", 13), visSeg), visNote);

        col.Children.Add(Form.Section("Modes", null,
            Form.ModeToggle(Icons.Eye, "Mode discret", "Bulle réduite en verre transparent qui prend la couleur de ce qu'il y a dessous, sans animation ni voix. La réponse s'efface seule après 10 s.", PrefKey.Discreet),
            visRow,
            Form.ModeToggle(Icons.EyeOff, "Mode privé", "Rien n'est enregistré : ni historique, ni mémoire de conversation.", PrefKey.PrivateMode),
            Form.ModeToggle(Icons.TextCursor, "Envoi immédiat du texte surligné", "Si du texte est surligné quand tu appelles l'app (double appui, ou maintien sans parler), il part tout de suite à Claude, sans rien écrire.", PrefKey.AutoSendSelection),
            Form.ModeToggle(Icons.Attach, "Joindre la sélection de l'Explorateur", "Si des fichiers ou un dossier sont sélectionnés dans l'Explorateur (ou sur le Bureau) quand tu appelles l'app, ils sont joints à ta question. Tu peux aussi glisser des fichiers sur la bulle.", PrefKey.AttachExplorerSelection),
            Form.ModeToggle(Icons.Agent, "Bulle traversante", "La souris passe à travers la bulle : la page dessous ne voit jamais le curseur la quitter. Maintiens Maj pour cliquer sur la bulle.", PrefKey.ClickThrough),
            Form.ModeToggle(Icons.Globe, "Recherche web et API gratuites", "Pour l'actualité, la météo, les cours, Wikipédia… Claude ne cherche que si l'écran ne suffit pas (~0,01 $ par recherche web, API publiques gratuites).", PrefKey.WebSearch)));

        // Question silencieuse (désactivée par défaut)
        var silentQuestion = new TextBox
        {
            Text = Prefs.GetString(PrefKey.SilentQuestion),
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 30,
        };
        silentQuestion.TextChanged += (_, _) => Prefs.Set(PrefKey.SilentQuestion, silentQuestion.Text);
        var deliveryNote = Theme.Text("", 11.5, wrap: true);
        var speedSeg = new Segmented(Enum.GetValues<TypingSpeed>().Select(t => (((int)t).ToString(), t.Label())),
            ((int)Prefs.SilentTypingSpeed).ToString());
        speedSeg.Changed += v => Prefs.Set(PrefKey.SilentTypingSpeed, int.TryParse(v, out var n) ? n : 1);
        var speedRow = Form.Row(Theme.Text("Vitesse de frappe", 13), speedSeg);
        string[] styleDetails =
        [
            "Un voile à peine teinté sur la bonne réponse, sans contour.",
            "Un trait très fin sous la bonne réponse.",
            "Un point minuscule juste à gauche de la bonne réponse.",
        ];
        var styleNote = Theme.Text(styleDetails[Prefs.SilentHighlightStyle] + " Plus pâle encore en mode discret.", 11.5, brush: Theme.SecondaryBrush, wrap: true);
        var styleSeg = new Segmented([("0", "Voile"), ("1", "Soulignement"), ("2", "Point")], Prefs.SilentHighlightStyle.ToString());
        styleSeg.Changed += v =>
        {
            Prefs.Set(PrefKey.SilentHighlightStyle, int.TryParse(v, out var n) ? n : 0);
            styleNote.Text = styleDetails[Prefs.SilentHighlightStyle] + " Plus pâle encore en mode discret.";
        };
        var styleRow = Theme.Column(4, Form.Row(Theme.Text("Indicateur", 13), styleSeg), styleNote);
        var fontSeg = new Segmented([("0", "Manuscrite"), ("1", "Normale")], Prefs.SilentNoteHandwritten ? "0" : "1");
        fontSeg.Changed += v => Prefs.Set(PrefKey.SilentNoteFont, v == "0" ? 0 : 1);
        var strengthSeg = new Segmented([("0", "Pâle"), ("1", "Normale"), ("2", "Forte")], Prefs.SilentNoteStrength.ToString());
        strengthSeg.Changed += v => Prefs.Set(PrefKey.SilentNoteStrength, int.TryParse(v, out var n) ? n : 1);
        var notesRow = Theme.Column(8,
            Form.Row(Theme.Text("Écriture", 13), fontSeg),
            Form.Row(Theme.Text("Intensité", 13), strengthSeg),
            Theme.Text("L'encre s'adapte au fond (bleu foncé sur fond clair, bleu pâle sur fond sombre). Un cran plus pâle en mode discret. Pour bien placer les réponses, préfère Sonnet ou Opus.", 11.5, brush: Theme.SecondaryBrush, wrap: true));
        void SyncDelivery()
        {
            var d = Prefs.SilentDelivery;
            deliveryNote.Text = d.Detail();
            deliveryNote.Foreground = d == SilentDelivery.Agent ? Theme.Frozen(Theme.Orange) : Theme.SecondaryBrush;
            speedRow.Visibility = d == SilentDelivery.TypeOnClick ? Visibility.Visible : Visibility.Collapsed;
            styleRow.Visibility = d == SilentDelivery.Highlight ? Visibility.Visible : Visibility.Collapsed;
            notesRow.Visibility = d == SilentDelivery.Annotate ? Visibility.Visible : Visibility.Collapsed;
        }
        SilentDelivery[] deliveryOrder = [SilentDelivery.Hover, SilentDelivery.Highlight, SilentDelivery.Annotate, SilentDelivery.TypeOnClick, SilentDelivery.Copy, SilentDelivery.Agent];
        var deliverySeg = new Segmented(deliveryOrder.Select(d => (((int)d).ToString(), d.Label())),
            ((int)Prefs.SilentDelivery).ToString());
        deliverySeg.Changed += v => { Prefs.Set(PrefKey.SilentDelivery, int.TryParse(v, out var n) ? n : 0); SyncDelivery(); };
        SyncDelivery();
        var silentOptions = Theme.Column(10,
            Form.Row(Theme.Text("Raccourci", 13),
                Theme.Text(Command.SilentAsk.ShortcutLabel() ?? "Aucun (Réglages › Commandes)", 13, brush: Theme.SecondaryBrush)),
            Theme.Column(4, Theme.Text("Question envoyée", 13), Form.Placeholder(silentQuestion, Prefs.SilentDefaultQuestion)),
            Theme.Column(6, Form.Row(Theme.Text("La réponse", 13), deliverySeg), deliveryNote),
            styleRow,
            notesRow,
            speedRow);
        silentOptions.Margin = new Thickness(36, 0, 0, 0);
        void SyncSilent(bool on) => silentOptions.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        SyncSilent(Prefs.SilentEnabled);
        col.Children.Add(Form.Section("Question silencieuse",
            "Désactivée par défaut. Le point : il pulse pendant la réflexion, devient plein quand la réponse est prête (cercle vide : clique dans un champ pour l'écrire), puis s'efface. Échap annule tout. Il n'apparaît pas dans les captures ni les partages d'écran. Le raccourci se change dans Réglages › Commandes.",
            Form.ModeToggle(Icons.Dot, "Question silencieuse",
                "Un raccourci envoie ton écran avec une question préenregistrée, sans ouvrir de bulle. Seul un point de quelques pixels apparaît près du curseur.",
                PrefKey.SilentEnabled, SyncSilent),
            silentOptions));

        // Mémoire des conversations
        int[] dayChoices = [0, 1, 2, 3, 5, 7, 10, 14, 30];
        int current = Prefs.HistoryContextDays;
        if (!dayChoices.Contains(current)) dayChoices = dayChoices.Append(current).Order().ToArray();
        var daysPicker = Form.Picker(dayChoices.Select(d => (d.ToString(), d == 0 ? "Désactivé" : $"{d} jour{(d > 1 ? "s" : "")}")),
            current.ToString(), v => Prefs.HistoryContextDays = int.TryParse(v, out var d) ? d : 5);
        col.Children.Add(Form.Section("Mémoire des conversations",
            "Claude (et l'agent) peut relire tes conversations de cette période quand tu y fais référence (« avec ce que tu as fait dans la discussion précédente, fais… »), et tu peux en reprendre une depuis l'Historique. Tout reste sur ce PC ; rien en mode privé.",
            Form.Row(Theme.Text("Conversations passées accessibles", 13), daysPicker)));

        // Mode Agent
        var fastRow = Form.Toggle("Mode rapide", PrefKey.AgentFast, "Opus 5.5 répond jusqu'à 2,5× plus vite. Coût de l'agent doublé (8 $ / 40 $ par million de tokens).");
        void SyncFast() => fastRow.Visibility = Prefs.AgentModel == ModelChoice.Opus ? Visibility.Visible : Visibility.Collapsed;
        var modelPicker = Form.Picker(Enum.GetValues<ModelChoice>().Select(m => (m.Id(), m.Label())), Prefs.AgentModel.Id(),
            v => { Prefs.Set(PrefKey.AgentModel, v); SyncFast(); });
        SyncFast();
        var confirmNote = Theme.Text("", 11.5, wrap: true);
        void SyncConfirm()
        {
            bool c = Prefs.AgentConfirm;
            confirmNote.Text = c ? $"Tu valides chaque clic ou frappe ({Command.ApproveAction.ShortcutLabel() ?? "Entrée"} pour autoriser)."
                : "L'agent agit librement, sans rien demander. Il s'arrête quand même avant un paiement, un envoi de message, une suppression ou un mot de passe. Échap l'arrête à tout moment.";
            confirmNote.Foreground = c ? Theme.SecondaryBrush : Theme.Frozen(Theme.Orange);
        }
        var seg = new Segmented([("ask", "Demander"), ("auto", "Automatique")], Prefs.AgentConfirm ? "ask" : "auto");
        seg.Changed += v => { Prefs.AgentConfirm = v == "ask"; SyncConfirm(); };
        SyncConfirm();
        col.Children.Add(Form.Section("Mode Agent",
            "Active-le avec le bouton « souris » de la barre : Claude utilise alors ta souris et ton clavier pour faire la tâche. Échap l'arrête à tout moment.",
            Form.Row(Theme.Text("Modèle de l'agent", 13), modelPicker),
            fastRow,
            Form.Row(Theme.Text("Actions de l'agent", 13), seg),
            confirmNote));

        // Mises à jour
        var repo = new TextBox { Text = Prefs.UpdateRepo, MinWidth = 260 };
        repo.LostFocus += (_, _) => Prefs.Set(PrefKey.UpdateRepo, repo.Text.Trim());
        repo.TextChanged += (_, _) => Prefs.Set(PrefKey.UpdateRepo, repo.Text.Trim());
        var status = Theme.Text("", 11.5, brush: Theme.SecondaryBrush, wrap: true);
        var checkBtn = Form.Button("Rechercher maintenant", async () => await Updater.Shared.Check(true));
        void SyncUpdate()
        {
            status.Text = Updater.Shared.Status.Length == 0 ? $"Version {Updater.CurrentVersion}" : Updater.Shared.Status;
            checkBtn.IsEnabled = !Updater.Shared.Busy;
        }
        updaterHandler = () => Dispatcher.BeginInvoke(SyncUpdate);
        Updater.Shared.Changed += updaterHandler;
        SyncUpdate();
        col.Children.Add(Form.Section("Mises à jour",
            "Les nouvelles versions sont publiées dans les Releases du dépôt (scripts/release.sh), avec l'exécutable Windows. Elles ne sont téléchargées que depuis ce dépôt, en HTTPS, et vérifiées avant installation.",
            Form.Row(Theme.Text("Dépôt GitHub", 13), Form.Placeholder(repo, "propriétaire/intelligent-cursor")),
            Form.Toggle("Rechercher automatiquement (toutes les 6 h)", PrefKey.AutoUpdate),
            Form.Row(status, checkBtn)));

        // Expérience
        col.Children.Add(Form.Section("Expérience", null,
            Form.Toggle("Mode vidéo : plusieurs captures pendant que tu parles", PrefKey.VideoMode),
            Form.Toggle("Montrer les éléments à l'écran avec un pointeur animé", PrefKey.Pointing),
            Form.Toggle("Lire les réponses à voix haute", PrefKey.SpeakAnswers),
            Form.Row(Theme.Text("Langue de la voix", 13), Form.Picker(Languages, Prefs.Language, v => Prefs.Set(PrefKey.Language, v)))));
        return col;
    }

    public static readonly (string, string)[] Languages =
    [
        ("fr-FR", "Français"), ("en-US", "English (US)"), ("en-GB", "English (UK)"),
        ("es-ES", "Español"), ("de-DE", "Deutsch"), ("it-IT", "Italiano"),
    ];

    // MARK: - Intelligence

    private static readonly (string, string)[] Presets =
    [
        ("Réponse seule", "Réponds uniquement par la réponse, sans introduction ni explication."),
        ("Montre-moi seulement", "N'écris aucun texte : montre-moi seulement l'élément à l'écran avec le pointeur."),
        ("Étapes", "Donne des étapes numérotées, une seule action par étape, et montre chaque élément à l'écran."),
        ("Pédagogue", "Explique simplement, comme à un débutant, en une ou deux phrases."),
    ];

    private FrameworkElement Intelligence()
    {
        var col = new Stack(Orientation.Vertical, 0);

        // Fournisseur : Claude (toutes les fonctions) ou une API compatible OpenAI.
        var holder = new ContentControl();
        void ShowProvider(Provider p) => holder.Content = ProviderPanel(p);
        var picker = Form.Picker(ProviderInfo.All.Select(p => (p.Id(), p.Label())), ProviderInfo.Current.Id(), v =>
        {
            ProviderInfo.Current = ProviderInfo.FromId(v);
            ShowProvider(ProviderInfo.Current);
        });
        picker.MinWidth = 260;
        col.Children.Add(Form.Section("Fournisseur",
            "Claude a toutes les fonctions. Les autres répondent à tes questions et voient ton écran si le modèle lit les images ; la recherche web et le mode Agent restent avec Claude (clé Anthropic).",
            Form.Row(Theme.Text("Répondre avec", 13), picker)));
        col.Children.Add(holder);
        ShowProvider(ProviderInfo.Current);

        // Style
        // Limite d'appels
        string[] unitNames = ["secondes", "minutes", "heures"];
        var rateSummary = Theme.Text("", 11.5, brush: Theme.SecondaryBrush, wrap: true);
        void SyncSummary()
        {
            int c = Prefs.RateLimitCount, p = Prefs.RateLimitPeriod, g = Prefs.RateLimitMinGap;
            string unit = unitNames[Prefs.RateLimitUnit];
            string per = p == 1 ? "par " + unit.TrimEnd('s') : $"toutes les {p} {unit}";
            rateSummary.Text = $"{c} appel{(c > 1 ? "s" : "")} {per}" + (g > 0 ? $", au moins {g} s entre deux." : ".");
        }
        var countBox = Form.NumberBox(Prefs.RateLimitCount, 1, 10_000, n => { Prefs.RateLimitCount = n; SyncSummary(); });
        var periodBox = Form.NumberBox(Prefs.RateLimitPeriod, 1, 999, n => { Prefs.RateLimitPeriod = n; SyncSummary(); }, 52);
        var unitPicker = Form.Picker([("0", "secondes"), ("1", "minutes"), ("2", "heures")], Prefs.RateLimitUnit.ToString(),
            v => { Prefs.RateLimitUnit = int.TryParse(v, out var u) ? u : 1; SyncSummary(); });
        unitPicker.MinWidth = 120;
        var gapBox = Form.NumberBox(Prefs.RateLimitMinGap, 0, 3600, n => { Prefs.RateLimitMinGap = n; SyncSummary(); }, 52);
        var presetRow = new WrapPanel();
        presetRow.Children.Add(Theme.Text("Préréglages :", 11.5, brush: Theme.SecondaryBrush));
        foreach (var (title, c, p, u, g) in new[] { ("Prudent", 5, 1, 1, 3), ("Normal", 20, 1, 1, 0), ("Large", 200, 1, 2, 0) })
        {
            var link = Form.Link(title, () =>
            {
                countBox.Text = c.ToString(); periodBox.Text = p.ToString(); gapBox.Text = g.ToString();
                Prefs.RateLimitCount = c; Prefs.RateLimitPeriod = p; Prefs.RateLimitMinGap = g;
                Prefs.RateLimitUnit = u;
                unitPicker.SelectedIndex = u;
                SyncSummary();
            }, 11.5);
            link.Margin = new Thickness(10, 0, 0, 0);
            presetRow.Children.Add(link);
        }
        SyncSummary();
        var rateRows = Theme.Column(10,
            Form.Row(Theme.Text("Au maximum", 13), Theme.Row(8, countBox, Theme.Text("appels", 13))),
            Form.Row(Theme.Text("Par période de", 13), Theme.Row(8, periodBox, unitPicker)),
            Form.Row(Theme.Text("Écart minimal entre deux appels", 13), Theme.Row(8, gapBox, Theme.Text("s", 13))),
            rateSummary, presetRow);
        void SyncRate() => rateRows.Visibility = Prefs.RateLimitEnabled ? Visibility.Visible : Visibility.Collapsed;
        SyncRate();
        col.Children.Add(Form.Section("Limite d'appels",
            "Désactivée par défaut. Au-delà de la limite, la demande suivante attend qu'une place se libère au lieu d'échouer. Compte tout : questions, recherches, chaque étape de l'agent et les tâches en arrière-plan.",
            Form.Toggle("Limiter les appels à l'API", PrefKey.RateLimitEnabled, changed: _ => SyncRate()),
            rateRows));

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
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var chips = new List<(Chip, string)>();
        var clear = Form.Link("Effacer", () => custom.Text = "", 12);
        clear.VerticalAlignment = VerticalAlignment.Center;
        void SyncChips()
        {
            foreach (var (c, v) in chips) c.SetSelected(custom.Text == v);
            clear.Visibility = custom.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        custom.TextChanged += (_, _) => { Prefs.Set(PrefKey.CustomInstructions, custom.Text); SyncChips(); };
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

    /// Clé, adresse et modèle du fournisseur choisi.
    private FrameworkElement ProviderPanel(Provider p)
    {
        var col = new Stack(Orientation.Vertical, 0);
        col.Children.Add(Form.Section(p.NeedsKey() ? $"Clé API {p.ShortName()}" : "Clé API (facultative)", null, KeyRows(p)));

        if (p == Provider.Anthropic)
        {
            var effort = new Segmented([("low", "Rapide"), ("medium", "Équilibrée"), ("high", "Approfondie")], Prefs.Effort);
            effort.Changed += v => Prefs.Set(PrefKey.Effort, v);
            col.Children.Add(Form.Section("Modèle", null,
                Form.Row(Theme.Text("Modèle", 13), Form.Picker(Enum.GetValues<ModelChoice>().Select(m => (m.Id(), m.Label())), Prefs.Model.Id(), v => Prefs.Set(PrefKey.Model, v))),
                Form.Row(Theme.Text("Réflexion", 13), effort)));
            return col;
        }

        // Adresse de l'API compatible OpenAI
        var url = new TextBox { Text = p.Url(), MinWidth = 300, VerticalContentAlignment = VerticalAlignment.Center };
        url.TextChanged += (_, _) => p.SetUrl(url.Text);
        var urlRow = Form.Row(Theme.Text("Adresse", 13), p.EditableUrl() ? Form.Placeholder(url, "https://…/v1") : url);

        // Modèle : saisie libre, ou choisi dans la liste du fournisseur.
        var model = new ComboBox { IsEditable = true, MinWidth = 300, IsTextSearchEnabled = false };
        SmoothScrollViewer.PassWheelToParent(model);
        if (p.DefaultModel() is { Length: > 0 } suggestion) model.Items.Add(suggestion);
        model.Text = p.Model();
        model.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) => p.SetModel(model.Text)));
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string m) p.SetModel(m); };
        var status = Theme.Text("", 11.5, brush: Theme.SecondaryBrush, wrap: true);
        status.Visibility = Visibility.Collapsed;
        Button? load = null;
        load = Form.Button("Charger la liste", async () =>
        {
            load!.IsEnabled = false;
            status.Visibility = Visibility.Visible;
            status.Text = "Chargement des modèles…";
            try
            {
                var list = await CompatClient.ListModels(p, p.Key());
                var current = model.Text;
                model.Items.Clear();
                foreach (var m in list) model.Items.Add(m);
                model.Text = current;
                status.Text = list.Count == 0
                    ? "Le fournisseur n'a renvoyé aucun modèle."
                    : $"{list.Count} modèles : ouvre la liste et choisis-en un qui lit les images (vision) pour qu'il voie ton écran.";
                if (list.Count > 0) model.IsDropDownOpen = true;
            }
            catch (Exception e) { status.Text = e is ProviderException ? e.Message : $"Impossible de charger la liste : {e.Message}"; }
            finally { load.IsEnabled = true; }
        });
        var modelRow = Form.Row(Theme.Text("Modèle", 13), Theme.Row(8, model, load));

        string footer = p switch
        {
            Provider.Local => "Ollama : installe-le puis télécharge un modèle qui lit les images (ex. « ollama pull gemma3 »). LM Studio : adresse http://localhost:1234/v1. Tout reste sur ton PC.",
            Provider.Custom => "N'importe quel serveur compatible OpenAI (/v1/chat/completions) : vLLM, LocalAI, Azure OpenAI, un proxy d'entreprise…",
            Provider.DeepSeek => "Les modèles DeepSeek ne lisent pas les images : ils répondent sans voir ton écran.",
            _ => "Choisis un modèle qui lit les images (vision) pour qu'il voie ton écran ; sinon il répond sans la capture.",
        };
        col.Children.Add(Form.Section("Modèle", footer, urlRow, modelRow, status));
        return col;
    }

    /// Champ de clé chiffrée (DPAPI) avec Coller / Enregistrer et l'état.
    private static UIElement[] KeyRows(Provider p)
    {
        var key = new PasswordBox { Password = p.Key() ?? "", MinWidth = 260, VerticalContentAlignment = VerticalAlignment.Center };
        var dot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        var keyStatus = Theme.Text("", 11.5, brush: Theme.SecondaryBrush);
        void SyncKey()
        {
            bool stored = p.Key() != null;
            dot.Fill = Theme.Frozen(stored || !p.NeedsKey() ? Theme.Green : Theme.Orange);
            keyStatus.Text = stored ? "Clé enregistrée (chiffrée pour ta session Windows)"
                : p.NeedsKey() ? "Colle ta clé puis clique sur Enregistrer" : "Pas de clé nécessaire pour un serveur local";
        }
        Button? save = null;
        async void Save()
        {
            var k = key.Password.Trim();
            if (k.Length == 0 && p.NeedsKey()) return;
            p.SaveKey(k);
            SyncKey();
            if (save == null) return;
            save.Content = "Enregistrée";
            await Task.Delay(1500);
            save.Content = "Enregistrer";
        }
        save = Form.Button("Enregistrer", Save, accent: true);
        key.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); };
        var paste = Form.Button("Coller", () =>
        {
            if (ClipboardHelper.GetText() is string s) key.Password = s.Trim();
        });
        paste.ToolTip = "Coller depuis le presse-papiers";
        var keyRow = new DockPanel();
        var keyButtons = Theme.Row(8, paste, save);
        keyButtons.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(keyButtons, Dock.Right);
        keyRow.Children.Add(keyButtons);
        keyRow.Children.Add(key);
        UIElement? link = p.KeyUrl() is string u
            ? Form.Link(p == Provider.Local ? "Télécharger Ollama" : "Créer une clé", () => Form.Open(u))
            : null;
        var statusRow = Form.Row(Theme.Row(6, dot, keyStatus), link);
        SyncKey();
        return [keyRow, statusRow];
    }

    // MARK: - Autorisations

    private FrameworkElement Permissions()
    {
        var holder = new ContentControl();
        string? last = null;
        void Build()
        {
            var lang = Prefs.Language;
            var sig = $"{hookRunning()}{SpeechRecognizer.MicrophoneAllowed}{SpeechRecognizer.OnlineSpeechAllowed}{SpeechRecognizer.LanguageInstalled(lang)}{lang}";
            if (sig == last) return;
            last = sig;
            var langName = Languages.FirstOrDefault(l => l.Item1 == lang).Item2 ?? lang;
            holder.Content = Form.Section(null,
                "Sur Windows, aucune autorisation d'écran ni d'accessibilité n'est nécessaire. La bulle et le pointeur sont invisibles des captures d'écran. Le double appui (écrire) fonctionne même sans micro.",
                PermissionRow(Icons.Keyboard, "Raccourci clavier global", $"Déclencheur : {KeyConfig.Shared.Trigger.Label}", hookRunning(), "Réessayer", retryHook),
                PermissionRow(Icons.Mic, "Microphone", "Paramètres › Confidentialité › Microphone : autoriser les applications de bureau", SpeechRecognizer.MicrophoneAllowed,
                    "Ouvrir", () => Form.Open("ms-settings:privacy-microphone")),
                PermissionRow(Icons.Globe, "Reconnaissance vocale en ligne", "Paramètres › Confidentialité › Voix : nécessaire pour dicter tes questions", SpeechRecognizer.OnlineSpeechAllowed,
                    "Ouvrir", () => Form.Open("ms-settings:privacy-speech")),
                PermissionRow(Icons.Translate, $"Langue de dictée : {langName}", "Paramètres › Heure et langue › Langue : module « Reconnaissance vocale »", SpeechRecognizer.LanguageInstalled(lang),
                    "Ouvrir", () => Form.Open("ms-settings:regionlanguage")));
        }
        Build();
        permissionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        permissionTimer.Tick += (_, _) => Build();
        permissionTimer.Start();
        return holder;
    }

    private static FrameworkElement PermissionRow(string glyph, string title, string detail, bool ok, string action, Action fix)
    {
        var g = Theme.Glyph(glyph, 15);
        g.Width = 24;
        var left = Form.IconLabel(g, Form.Labeled(title, detail));
        UIElement right = ok
            ? Theme.Row(6, Theme.Glyph(Icons.CheckCircle, 16, Theme.Frozen(Theme.Green)), Theme.Text("Autorisé", 12, brush: Theme.SecondaryBrush))
            : Form.Button(action, fix);
        return Form.Row(left, right);
    }
}
