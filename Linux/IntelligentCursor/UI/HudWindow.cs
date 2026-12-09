using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using AppTheme = IntelligentCursor.Theme;

namespace IntelligentCursor;

internal sealed class HudActions
{
    public required Action<string> Submit;
    public required Action Close;
    public required Action Copy;
    public required Action Insert;
    public required Action<QuickAction> Quick;
    public required Action NewConversation;
    public required Action ToggleAgent;
    public required Action ToggleHumanize;
    public required Action<Decision> Approve;
    public required Action<IEnumerable<string>> Attach;
    public required Action<Attachment> RemoveAttachment;
    public required Action PauseAgent;
    public required Action StopAgent;
}

/// Dimensions : normales, ou réduites en mode discret.
internal sealed record HudMetrics(double Width, double BarHeight, double BarInset, double Orb, double Font,
    double CardPadding, double Radius, double MaxAnswerHeight)
{
    public static readonly HudMetrics Normal = new(440, 48, 13, 22, 14.5, 18, 22, 360);
    public static readonly HudMetrics Discreet = new(320, 36, 10, 9, 13, 12, 14, 200);
    public static HudMetrics For(AppState s) => s.Discreet ? Discreet : Normal;
}

/// Tout ce qui s'affiche près du curseur (en bas à droite par défaut, de l'autre côté près des bords).
/// Sur Linux : fenêtre X11 normale (elle doit pouvoir recevoir le clavier), sans décoration, au-dessus des autres,
/// à la taille de son contenu ; un coin intérieur est posé sur la pointe de la souris. Elle est « traversante » :
/// la souris passe à travers (forme d'entrée vide) sauf si Maj est maintenue ou si la barre a le clavier.
/// Pas de verre capturé comme sur Windows : un fond translucide selon la visibilité choisie.
internal sealed class HudWindow : Window
{
    public const double Inset = 44;

    private readonly AppState state;
    private readonly HudActions actions;
    private nint xid;
    private Native.POINT anchor;
    private bool follow, interactive, clickThrough = true, passThrough, transparent;
    private nint previousForeground;
    private readonly DispatcherTimer timer;
    private int hideGeneration;
    private bool updateQueued;
    private bool copied;
    private int copiedGeneration;
    private Action? fade;

    private static readonly IBrush NormalStroke = AppTheme.GlassStroke;
    private static readonly IBrush DiscreetStroke = AppTheme.Frozen(AppTheme.Dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
    private static readonly IBrush FaintStroke = AppTheme.Frozen(AppTheme.Dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0x00, 0x00, 0x00));
    /// Mode discret invisible : pas de panneau, juste un liseré très fin de la couleur opposée sous les lettres
    /// (comme un sous-titre), pour rester lisible sur un fond de même couleur sans faire de tache autour du texte.
    private static readonly DropShadowEffect Halo = new()
    {
        Color = AppTheme.Dark ? Colors.Black : Colors.White, BlurRadius = 2.5, OffsetX = 0, OffsetY = 0, Opacity = 0.45,
    };
    private int appliedLevel = int.MinValue;

    /// Info-bulles : jamais en mode discret (une bulle qui surgit trahirait l'app).
    private readonly Dictionary<Control, string?> tips = new();

    // Éléments
    private readonly Grid root;
    private readonly Stack column;
    // Écoute
    private readonly SmoothBorder pill;
    private readonly Ellipse recDot;
    private readonly Waveform wave = new(22), smallWave = new(8);
    private readonly TextBlock transcript;
    private readonly TextBlock pillAgent;
    // Barre de chat
    private readonly SmoothBorder bar;
    private readonly Grid barGrid;
    private readonly Grid leading;
    private readonly Orb orb;
    private readonly Ellipse discreetDot;
    private readonly Grid fieldBox;
    private readonly TextBox field;
    private readonly TextBlock placeholder, questionLabel;
    private readonly Stack trailing;
    private readonly TextBlock privateGlyph;
    private readonly SmoothBorder humanizeBtn, agentBtn, sendBtn, attachBtn;
    private readonly TextBlock humanizeGlyph, agentGlyph, sendGlyph;
    // Pièces jointes
    private readonly WrapPanel attachRow = new();
    private List<Attachment> shownAttachments = new();
    private readonly Spinner spinner = new(16);
    // Actions rapides
    private readonly Stack quickRow;
    private readonly SmoothBorder cmdHint;
    private readonly TextBlock cmdHintText, cmdHintGlyph;
    private readonly SmoothBorder selectionCapsule;
    private readonly TextBlock selectionText;
    private readonly List<PillButton> quickButtons = new();
    // Carte de réponse
    private readonly SmoothBorder card;
    private readonly Stack cardStack;
    private readonly TextBlock cardQuestion;
    private readonly Stack agentLog;
    private readonly TextBlock agentTitle, autoBadge;
    private readonly SmoothBorder autoBadgeBox;
    private readonly TextBlock stopAgent, pauseAgent;
    private readonly Stack pausedRow;
    private readonly TextBlock pausedText;
    private readonly Stack steps;
    private readonly ShimmerText thinking = new();
    private readonly Stack errorRow;
    private readonly TextBlock errorText;
    private readonly TextBlock narration;
    private readonly Stack lookRow;
    private readonly ScrollViewer answerScroll;
    private readonly SmoothBorder finalBox;
    private readonly SelectableTextBlock finalText;
    private readonly PillButton finalCopy;
    private readonly TextBlock finalCopyGlyph, finalCopyLabel;
    private readonly MarkdownView markdown = new();
    private readonly ShimmerText activityShimmer = new();
    private readonly TextBlock noteText;
    private readonly SmoothBorder approvalBar;
    private readonly TextBlock approvalText, allowLabel;
    private readonly PillButton allAllow;
    private readonly DockPanel footer;
    private readonly TextBlock footerMeta, clickHint;
    private readonly IconButton insertBtn, copyBtn, newBtn, closeBtn;

    public HudWindow(AppState state, HudActions actions)
    {
        this.state = state;
        this.actions = actions;
        Title = "Intelligent Cursor";
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(-10000, -10000);
        FontFamily = AppTheme.Font;
        UseLayoutRounding = true;
        xid = TryGetPlatformHandle()?.Handle ?? 0;
        CaptureGuard.Register(this);

        // MARK: Pastille d'écoute
        recDot = new Ellipse { Width = 7, Height = 7, Fill = AppTheme.Frozen(AppTheme.Red), VerticalAlignment = VerticalAlignment.Center };
        transcript = AppTheme.Text("", 13.5, FontWeight.Medium, wrap: true);
        transcript.MaxWidth = 300;
        transcript.MaxHeight = 13.5 * 1.4 * 2;
        transcript.TextTrimming = TextTrimming.CharacterEllipsis;
        transcript.VerticalAlignment = VerticalAlignment.Center;
        smallWave.RenderTransform = new ScaleTransform(0.7, 0.7);
        smallWave.RenderTransformOrigin = RelativePoint.Center;
        pillAgent = AppTheme.Glyph(Icons.Agent, 11, AppTheme.AccentBrush);
        tips[pillAgent] = "Mode Agent : je ferai la tâche moi-même";
        var pillRow = AppTheme.Row(10, recDot, wave, smallWave, transcript, pillAgent);
        foreach (var c in pillRow.Children) c.VerticalAlignment = VerticalAlignment.Center;
        pill = AppTheme.Glass(pillRow, 100, padding: new Thickness(14, 10, 14, 10));

        // MARK: Barre de chat
        orb = new Orb(22);
        discreetDot = new Ellipse
        {
            Width = 9, Height = 9,
            Fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(AppTheme.Aurora[0], 0), new GradientStop(AppTheme.Aurora[1], 1) },
            },
            VerticalAlignment = VerticalAlignment.Center,
        };
        leading = new Grid { VerticalAlignment = VerticalAlignment.Center };
        leading.Children.Add(orb);
        leading.Children.Add(discreetDot);

        field = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = AppTheme.PrimaryBrush,
            CaretBrush = AppTheme.AccentBrush,
            SelectionBrush = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.45)),
            FontFamily = AppTheme.Font,
            FontSize = 14.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            MinHeight = 0,
            // Plusieurs lignes : la barre grandit (jusqu'à 6 lignes, puis défilement).
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(field, Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden);
        PlainTextBox(field);
        tips[field] = "Entrée pour envoyer · Maj+Entrée pour aller à la ligne · /bg tâche pour la faire en arrière-plan";
        field.TextChanged += (_, _) =>
        {
            var t = field.Text ?? "";
            if (state.Typed != t) state.Typed = t;
            QueueUpdate();
        };
        field.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return)) return;
            e.Handled = true;
            // Maj+Entrée (ou Ctrl+Entrée) : nouvelle ligne au point d'insertion.
            if ((e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0)
            {
                var t = field.Text ?? "";
                int s = Math.Clamp(Math.Min(field.SelectionStart, field.SelectionEnd), 0, t.Length);
                int en = Math.Clamp(Math.Max(field.SelectionStart, field.SelectionEnd), 0, t.Length);
                field.Text = t[..s] + "\n" + t[en..];
                field.SelectionStart = field.SelectionEnd = field.CaretIndex = s + 1;
            }
            else Send();
        }, RoutingStrategies.Tunnel);
        field.AddHandler(PointerPressedEvent, (_, _) => { if (!IsKey) MakeKey(); }, RoutingStrategies.Tunnel);
        placeholder = AppTheme.Text("", 14.5, brush: AppTheme.TertiaryBrush);
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        questionLabel = AppTheme.Text("", 14.5, brush: AppTheme.SecondaryBrush);
        questionLabel.VerticalAlignment = VerticalAlignment.Center;
        fieldBox = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        fieldBox.Children.Add(placeholder);
        fieldBox.Children.Add(field);
        fieldBox.Children.Add(questionLabel);

        privateGlyph = AppTheme.Glyph(Icons.EyeOff, 11, AppTheme.TertiaryBrush);
        tips[privateGlyph] = "Mode privé : rien n'est enregistré";
        (humanizeBtn, humanizeGlyph) = RoundToggle(Icons.Scribble, () => actions.ToggleHumanize());
        (agentBtn, agentGlyph) = RoundToggle(Icons.Agent, () => actions.ToggleAgent());
        var attachMenu = new ContextMenu();
        var pickFiles = new MenuItem { Header = "Fichiers…" };
        pickFiles.Click += (_, _) => PickAttachments(folder: false);
        var pickFolder = new MenuItem { Header = "Dossier…" };
        pickFolder.Click += (_, _) => PickAttachments(folder: true);
        attachMenu.Items.Add(pickFiles);
        attachMenu.Items.Add(pickFolder);
        SmoothBorder? attach = null;
        (attachBtn, _) = RoundToggle(Icons.Attach, () => attachMenu.Open(attach));
        attach = attachBtn;
        tips[attachBtn] = "Joindre des fichiers ou un dossier (ou glisse-les sur la bulle)";
        sendGlyph = AppTheme.Glyph(Icons.Up, 12);
        sendGlyph.FontWeight = FontWeight.Bold;
        sendBtn = new SmoothBorder { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Child = sendGlyph, Cursor = Ui.Hand };
        sendBtn.OnClick(Send);
        trailing = AppTheme.Row(6, privateGlyph, attachBtn, humanizeBtn, agentBtn, sendBtn, spinner);
        foreach (var c in trailing.Children) c.VerticalAlignment = VerticalAlignment.Center;
        trailing.VerticalAlignment = VerticalAlignment.Center;

        barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barGrid.Children.Add(leading);
        barGrid.Children.Add(fieldBox);
        barGrid.Children.Add(trailing);
        Grid.SetColumn(fieldBox, 1);
        bar = AppTheme.Glass(barGrid, 100);

        // MARK: Actions rapides
        selectionText = AppTheme.Text("", 11, brush: AppTheme.SecondaryBrush);
        selectionCapsule = AppTheme.Glass(AppTheme.Row(5, AppTheme.Glyph(Icons.Quote, 10), selectionText), 100, shadow: false,
            padding: new Thickness(10, 5, 10, 5));
        tips[selectionCapsule] = "Texte sélectionné : il sera joint à ta question.";
        var buttons = new Stack(Orientation.Horizontal, 6);
        foreach (var a in QuickActionExt.All)
        {
            var qa = a;
            var content = AppTheme.Row(6, AppTheme.Glyph(a.Symbol(), 11.5, AppTheme.PrimaryBrush), AppTheme.Text(a.Title(), 12, FontWeight.Medium));
            var btn = new PillButton(content, () => actions.Quick(qa), AppTheme.GlassFill, AppTheme.Fill(0.08))
            {
                BorderBrush = AppTheme.GlassStroke,
                BorderThickness = new Thickness(1),
                HoverAsOverlay = true,   // le fond est le verre ; le survol l'éclaire par-dessus
            };
            btn.SetShadow(0.08, 12, 3);
            quickButtons.Add(btn);
            buttons.Children.Add(btn);
        }
        quickRow = AppTheme.Column(7, selectionCapsule, buttons);

        // Aide des commandes « / » tapées dans la barre.
        cmdHintGlyph = AppTheme.Glyph(Icons.Clock, 12, AppTheme.AccentBrush);
        cmdHintText = AppTheme.Text("", 11.5, FontWeight.Medium, AppTheme.SecondaryBrush, wrap: true);
        cmdHintText.MaxWidth = HudMetrics.Normal.Width - 50;
        var hintRow = AppTheme.Row(7, cmdHintGlyph, cmdHintText);
        cmdHintGlyph.VerticalAlignment = VerticalAlignment.Top;
        cmdHint = AppTheme.Glass(hintRow, 14, shadow: false, padding: new Thickness(12, 8, 12, 8));
        cmdHint.Width = HudMetrics.Normal.Width;

        // MARK: Carte de réponse
        cardQuestion = AppTheme.Text("", 12, FontWeight.Medium, AppTheme.SecondaryBrush, wrap: true);
        cardQuestion.MaxHeight = 12 * 1.4 * 2;
        cardQuestion.TextTrimming = TextTrimming.CharacterEllipsis;

        agentTitle = AppTheme.Text("", 11.5, FontWeight.SemiBold, AppTheme.SecondaryBrush);
        autoBadge = AppTheme.Text("AUTO", 9.5, FontWeight.Bold, AppTheme.AccentBrush);
        autoBadgeBox = new SmoothBorder { Child = autoBadge, CornerRadius = new CornerRadius(100), Background = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.14)), Padding = new Thickness(5, 1, 5, 1.5), VerticalAlignment = VerticalAlignment.Center };
        stopAgent = AppTheme.Text("Arrêter", 11.5, FontWeight.SemiBold, AppTheme.Frozen(AppTheme.Red));
        stopAgent.Cursor = Ui.Hand;
        stopAgent.OnClick(() => actions.StopAgent());
        pauseAgent = AppTheme.Text("Pause", 11.5, FontWeight.SemiBold, AppTheme.AccentBrush);
        pauseAgent.Cursor = Ui.Hand;
        pauseAgent.OnClick(() => actions.PauseAgent());
        var agentHeader = new DockPanel { LastChildFill = false };
        var agentLeft = AppTheme.Row(6, AppTheme.Glyph(Icons.Agent, 11, AppTheme.AccentBrush), agentTitle, autoBadgeBox);
        foreach (var c in agentLeft.Children) c.VerticalAlignment = VerticalAlignment.Center;
        var agentRight = AppTheme.Row(12, pauseAgent, stopAgent);
        DockPanel.SetDock(agentLeft, Dock.Left);
        DockPanel.SetDock(agentRight, Dock.Right);
        agentHeader.Children.Add(agentLeft);
        agentHeader.Children.Add(agentRight);
        steps = new Stack(Orientation.Vertical, 6);
        agentLog = AppTheme.Column(6, agentHeader, steps);
        pausedText = AppTheme.Text("", 12.5, brush: AppTheme.SecondaryBrush, wrap: true);
        pausedText.MaxWidth = HudMetrics.Normal.Width - 2 * HudMetrics.Normal.CardPadding - 24;
        pausedRow = AppTheme.Row(8, AppTheme.Glyph(Icons.Pause, 12, AppTheme.AccentBrush), pausedText);

        errorText = AppTheme.Text("", 13.5, wrap: true);
        errorRow = AppTheme.Row(8, AppTheme.Glyph(Icons.Warning, 13, AppTheme.Frozen(AppTheme.Orange)), errorText);
        errorText.MaxWidth = HudMetrics.Normal.Width - 2 * HudMetrics.Normal.CardPadding - 24;

        narration = AppTheme.Text("", 12.5, brush: AppTheme.SecondaryBrush, wrap: true);
        narration.MaxHeight = 12.5 * 1.4 * 3;
        narration.TextTrimming = TextTrimming.CharacterEllipsis;

        lookRow = AppTheme.Row(6, AppTheme.Glyph(Icons.Agent, 12), AppTheme.Text("Regarde à l'écran", 13.5, FontWeight.Medium, AppTheme.SecondaryBrush));

        // Réponse pure : texte sélectionnable + bouton Copier.
        finalText = new SelectableTextBlock
        {
            Foreground = AppTheme.PrimaryBrush,
            SelectionBrush = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.45)),
            FontFamily = AppTheme.Font,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Cursor = new Cursor(StandardCursorType.Ibeam),
            VerticalAlignment = VerticalAlignment.Center,
        };
        finalCopyGlyph = AppTheme.Glyph(Icons.Copy, 10, AppTheme.AccentBrush);
        finalCopyLabel = AppTheme.Text("Copier", 10.5, FontWeight.SemiBold, AppTheme.AccentBrush);
        finalCopy = new PillButton(AppTheme.Row(4, finalCopyGlyph, finalCopyLabel), () => actions.Copy(),
            AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.13)), AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.22)), new Thickness(7, 4, 7, 4))
        {
            VerticalAlignment = VerticalAlignment.Top,
        };
        var finalGrid = new DockPanel();
        DockPanel.SetDock(finalCopy, Dock.Right);
        finalCopy.Margin = new Thickness(10, 0, 0, 0);
        finalGrid.Children.Add(finalCopy);
        finalGrid.Children.Add(finalText);
        finalBox = new SmoothBorder
        {
            Child = finalGrid,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Background = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.08)),
            BorderBrush = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.35)),
            BorderThickness = new Thickness(1),
        };

        noteText = AppTheme.Text("", 11, brush: AppTheme.SecondaryBrush, wrap: true);
        var answerBody = AppTheme.Column(10, finalBox, markdown, activityShimmer, noteText);
        answerScroll = new ScrollViewer
        {
            Content = answerBody,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            MaxHeight = 360,
            Focusable = false,
        };
        markdown.ContextMenu = CopyMenu();

        // Validation d'une action de l'agent.
        approvalText = AppTheme.Text("", 13, FontWeight.Medium, wrap: true);
        approvalText.MaxHeight = 13 * 1.4 * 8; // une commande à approuver doit rester lisible
        approvalText.TextTrimming = TextTrimming.CharacterEllipsis;
        var stopBtn = SmallButton("Arrêter", () => actions.Approve(Decision.Stop));
        allAllow = SmallButton("Tout autoriser", () => actions.Approve(Decision.AllowAll));
        var menuArrow = SmallButton("▾", () => { });
        var allMenu = new ContextMenu();
        var forTask = new MenuItem { Header = "Pour cette tâche" };
        forTask.Click += (_, _) => actions.Approve(Decision.AllowAll);
        var always = new MenuItem { Header = "Toujours (mode automatique)" };
        always.Click += (_, _) => actions.Approve(Decision.Always);
        allMenu.Items.Add(forTask);
        allMenu.Items.Add(always);
        menuArrow.Click = () => allMenu.Open(menuArrow);
        tips[allAllow] = "Clic : pour cette tâche · Flèche : toujours, sans plus jamais demander";
        allowLabel = AppTheme.Text("Autoriser", 12, FontWeight.SemiBold, Brushes.White);
        var allowBtn = new PillButton(allowLabel, () => actions.Approve(Decision.Allow), AppTheme.AccentBrush,
            AppTheme.Frozen(Color.FromRgb(0x7A, 0x60, 0xF0)), new Thickness(12, 5, 12, 5)) { CornerRadius = new CornerRadius(7) };
        var approvalButtons = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(stopBtn, Dock.Left);
        approvalButtons.Children.Add(stopBtn);
        var rightButtons = AppTheme.Row(6, allAllow, menuArrow, allowBtn);
        DockPanel.SetDock(rightButtons, Dock.Right);
        approvalButtons.Children.Add(rightButtons);
        var approvalHead = AppTheme.Row(8, AppTheme.Glyph(Icons.Hand, 13, AppTheme.Frozen(AppTheme.Orange)), approvalText);
        approvalText.MaxWidth = HudMetrics.Normal.Width - 80;
        approvalBar = new SmoothBorder
        {
            Child = AppTheme.Column(10, approvalHead, approvalButtons),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(12),
            Background = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Orange, 0.1)),
            BorderBrush = AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Orange, 0.3)),
            BorderThickness = new Thickness(1),
        };

        // Pied de carte.
        footerMeta = AppTheme.Text("", 11, brush: AppTheme.TertiaryBrush);
        clickHint = AppTheme.Text(" · Maj pour cliquer", 11, brush: AppTheme.TertiaryBrush);
        tips[clickHint] = "La bulle laisse passer la souris : maintiens Maj pour cliquer dessus.";
        insertBtn = new IconButton(Icons.Insert, "", () => actions.Insert());
        copyBtn = new IconButton(Icons.Copy, "", () => actions.Copy());
        newBtn = new IconButton(Icons.Refresh, "", () => actions.NewConversation());
        closeBtn = new IconButton(Icons.Close, "", () => actions.Close());
        var footerButtons = AppTheme.Row(4, insertBtn, copyBtn, newBtn, closeBtn);
        var footerLeft = AppTheme.Row(0, footerMeta, clickHint);
        footerLeft.VerticalAlignment = VerticalAlignment.Center;
        footer = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(footerLeft, Dock.Left);
        DockPanel.SetDock(footerButtons, Dock.Right);
        footer.Children.Add(footerLeft);
        footer.Children.Add(footerButtons);

        cardStack = AppTheme.Column(12, cardQuestion, agentLog, thinking, errorRow, narration, pausedRow, lookRow, answerScroll, approvalBar, footer);
        card = AppTheme.Glass(cardStack, 22, padding: new Thickness(18, 16, 18, 16));

        attachRow.Orientation = Orientation.Horizontal;
        column = new Stack(Orientation.Vertical, 10, bar, pill, attachRow, cmdHint, quickRow, card);
        root = new Grid { Margin = new Thickness(Inset) };
        root.Children.Add(column);
        Content = root;

        foreach (var el in new Control[] { pill, bar, attachRow, cmdHint, quickRow, card }) el.IsVisible = false;

        // Glisser-déposer de fichiers ou de dossiers sur la bulle.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDrag);
        AddHandler(DragDrop.DragOverEvent, OnDrag);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var files = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
            if (files.Length == 0 || !AcceptsFiles) return;
            e.Handled = true;
            actions.Attach(files);
            if (state.CanType) MakeKey();
        });

        state.Changed += OnStateChanged;
        timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) => Tick();
        Opened += (_, _) =>
        {
            // La fenêtre X11 n'existe qu'à la première ouverture : on applique alors l'état traversant mémorisé.
            if (xid == 0) xid = TryGetPlatformHandle()?.Handle ?? 0;
            if (xid != 0) X11.SetClickThrough(xid, transparent);
        };
        // La taille suit le contenu : on replace le coin sur le curseur à chaque changement.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ClientSizeProperty && IsVisible) Layout();
        };
        Update();
    }

    /// Retire le fond, le cadre et le soulignement de focus du thème Fluent : le champ se fond dans la barre.
    private static void PlainTextBox(TextBox box)
    {
        foreach (var pseudo in new[] { "", ":pointerover", ":focus", ":focus-within" })
        {
            var sel = pseudo.Length == 0
                ? (Func<Selector?, Selector>)(x => x.OfType<TextBox>().Template().OfType<Border>().Name("PART_BorderElement"))
                : (x => x.OfType<TextBox>().Class(pseudo).Template().OfType<Border>().Name("PART_BorderElement"));
            box.Styles.Add(new Style(sel)
            {
                Setters =
                {
                    new Setter(Border.BackgroundProperty, Brushes.Transparent),
                    new Setter(Border.BorderBrushProperty, Brushes.Transparent),
                    new Setter(Border.BorderThicknessProperty, new Thickness(0)),
                },
            });
        }
    }

    private bool AcceptsFiles => state.Phase is Phase.Listening || state.CanType;

    private void OnDrag(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) && AcceptsFiles ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void PickAttachments(bool folder)
    {
        var picked = new List<string>();
        try
        {
            if (folder)
            {
                var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = true, Title = "Joindre un dossier" });
                picked.AddRange(r.Select(f => f.TryGetLocalPath()).OfType<string>());
            }
            else
            {
                var r = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = "Joindre des fichiers" });
                picked.AddRange(r.Select(f => f.TryGetLocalPath()).OfType<string>());
            }
        }
        catch (Exception e) { Log.Error("Choix des pièces jointes", e); }
        if (picked.Count > 0) actions.Attach(picked);
        if (state.CanType) MakeKey();
    }

    private void RebuildAttachments(HudMetrics m)
    {
        if (shownAttachments.SequenceEqual(state.Attachments)) return;
        shownAttachments = state.Attachments.ToList();
        foreach (var c in attachRow.Children.OfType<Control>()) tips.Remove(c);
        attachRow.Children.Clear();
        foreach (var a in shownAttachments)
        {
            var item = a;
            var name = AppTheme.Text(a.Name.Length > 28 ? a.Name[..27] + "…" : a.Name, 11.5, FontWeight.Medium);
            var remove = AppTheme.Glyph(Icons.Close, 8.5, AppTheme.TertiaryBrush);
            remove.Cursor = Ui.Hand;
            remove.Margin = new Thickness(2, 0, 0, 0);
            tips[remove] = "Retirer";
            remove.OnClick(() => actions.RemoveAttachment(item));
            var row = AppTheme.Row(6, AppTheme.Glyph(a.Glyph, 11, AppTheme.AccentBrush), name, remove);
            foreach (var c in row.Children) c.VerticalAlignment = VerticalAlignment.Center;
            var chip = AppTheme.Glass(row, 100, shadow: false, padding: new Thickness(10, 5, 9, 5));
            chip.Margin = new Thickness(0, 0, 6, 6);
            tips[chip] = a.Path;
            attachRow.Children.Add(chip);
        }
    }

    private static (SmoothBorder, TextBlock) RoundToggle(string glyph, Action click)
    {
        var g = AppTheme.Glyph(glyph, 11.5);
        var b = new SmoothBorder { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Child = g, Cursor = Ui.Hand, Background = Brushes.Transparent };
        b.OnClick(click);
        return (b, g);
    }

    private static PillButton SmallButton(string title, Action click) =>
        new(AppTheme.Text(title, 12, FontWeight.Medium), click, AppTheme.Fill(0.08), AppTheme.Fill(0.14), new Thickness(11, 5, 11, 5))
        {
            CornerRadius = new CornerRadius(7),
            BorderBrush = AppTheme.Fill(0.1),
            BorderThickness = new Thickness(0.6),
        };

    private ContextMenu CopyMenu()
    {
        var m = new ContextMenu();
        var copy = new MenuItem { Header = "Copier la réponse" };
        copy.Click += (_, _) => actions.Copy();
        m.Items.Add(copy);
        return m;
    }

    // MARK: - API

    public bool IsKey => IsVisible && IsActive;
    public bool IsMeasured => column.Bounds.Width > 2 && column.Bounds.Height > 2;

    /// Pendant une action de l'agent : les clics traversent la bulle.
    public bool PassThrough
    {
        get => passThrough;
        set
        {
            passThrough = value;
            if (value) SetTransparent(true);
        }
    }

    /// Mémorise l'app au premier plan (pour lui rendre le clavier ensuite).
    public void RememberForeground()
    {
        var fg = X11.ActiveWindow();
        if (fg != 0 && fg != xid) previousForeground = fg;
    }

    public void Present(bool following, bool interactive, bool key = false)
    {
        hideGeneration++;
        StopFade();
        anchor = Native.Cursor;
        follow = following;
        this.interactive = interactive;
        clickThrough = Prefs.ClickThrough;
        root.Opacity = 1;
        if (!IsVisible) Show();
        SetTransparent(true);
        Layout();
        if (xid != 0) X11.With(d => { X11.XRaiseWindow(d, xid); X11.XFlush(d); });
        if (key) MakeKey();
        timer.Start();
    }

    /// Fige la position et rend la bulle cliquable (fin de l'écoute).
    public void Open(bool key)
    {
        follow = false;
        interactive = true;
        if (key) MakeKey();
    }

    /// Donne le clavier à la barre de chat.
    public void MakeKey()
    {
        if (!IsVisible) return;
        RememberForeground();
        Activate();
        if (xid != 0) X11.Activate(xid);
        FocusField();
    }

    /// Rend le clavier à l'app au premier plan (sinon les frappes de l'agent iraient dans la bulle).
    public void ReleaseKey()
    {
        if (!IsKey) return;
        if (previousForeground != 0) X11.Activate(previousForeground);
    }

    public new void Hide()
    {
        follow = false;
        interactive = false;
        SetTransparent(true);
        if (IsKey) ReleaseKey();
        int gen = ++hideGeneration;
        // Laisse l'animation de fermeture se jouer.
        StopFade();
        double from = root.Opacity;
        long start = Environment.TickCount64;
        fade = () =>
        {
            double t = Math.Min(1, (Environment.TickCount64 - start) / 200.0);
            root.Opacity = from * (1 - t);
            if (t >= 1) StopFade();
        };
        Frames.Add(fade);
        Dispatcher.UIThread.Post(async () =>
        {
            await Task.Delay(350);
            if (gen != hideGeneration) return;
            timer.Stop();
            base.Hide();
        });
    }

    private void StopFade()
    {
        if (fade == null) return;
        Frames.Remove(fade);
        fade = null;
    }

    /// Le point (pixels écran) est-il sur du contenu visible ?
    public bool Contains(int x, int y)
    {
        if (!IsVisible || column.Bounds.Width < 2) return false;
        try
        {
            var a = column.PointToScreen(new Point(0, 0));
            var b = column.PointToScreen(new Point(column.Bounds.Width, column.Bounds.Height));
            return x >= Math.Min(a.X, b.X) - 4 && x <= Math.Max(a.X, b.X) + 4 && y >= Math.Min(a.Y, b.Y) - 4 && y <= Math.Max(a.Y, b.Y) + 4;
        }
        catch { return false; }
    }

    // MARK: - Position et souris

    private void Tick()
    {
        var m = Native.Cursor;
        if (follow && (m.X != anchor.X || m.Y != anchor.Y))
        {
            anchor = m;
            Layout();
        }
        // Tant que la bulle laisse passer la souris, la page dessous continue de voir le curseur
        // (survol, menus au survol…). Maj ou le clavier dans la barre la rendent cliquable.
        // Bouton gauche enfoncé hors de la bulle (fichiers glissés depuis le gestionnaire de fichiers) : elle doit pouvoir les recevoir.
        bool key = IsKey;
        bool buttonDown = X11.Pointer() is { } p && (p.Mask & X11.Button1Mask) != 0;
        bool dragging = AcceptsFiles && buttonDown && !key;
        bool shift = Native.IsDown(Vk.LShift) || Native.IsDown(Vk.RShift) || Native.IsDown(Vk.Shift);
        bool clickable = !clickThrough || key || shift || dragging;
        if (interactive && state.BubbleClickable != clickable) state.BubbleClickable = clickable;
        bool wantsMouse = interactive && !passThrough && clickable && Contains(m.X, m.Y);
        SetTransparent(!wantsMouse);
        // Visibilité changée dans les réglages pendant que la bulle est affichée : style mis à jour.
        if (Prefs.GlassLevel != appliedLevel) QueueUpdate();
    }

    // MARK: - Verre

    private IEnumerable<SmoothBorder> GlassPanels() =>
        new[] { pill, bar, card, cmdHint, selectionCapsule }.Concat(quickButtons).Concat(attachRow.Children.OfType<SmoothBorder>());

    /// Fond translucide d'un panneau (pas de flou d'arrière-plan sous X11) : verre dépoli (normal et « visible »),
    /// verre clair, voile à peine perceptible, ou rien (texte avec halo).
    private static IBrush GlassFill(int level)
    {
        if (level == -1) return AppTheme.GlassFill;
        if (level == 0) return Brushes.Transparent;
        byte a = level == 3 ? (byte)0xD8 : level == 2 ? (byte)0x80 : (byte)0x30;
        return AppTheme.Frozen(AppTheme.Dark ? Color.FromArgb(a, 0x22, 0x22, 0x28) : Color.FromArgb((byte)Math.Min(255, a + 12), 0xF6, 0xF6, 0xF8));
    }

    /// Style des panneaux : verre dépoli avec ombre (normal) ; en mode discret, selon la visibilité choisie :
    /// verre dépoli sans ombre, verre clair, voile à peine perceptible, ou rien (texte avec halo).
    private void ApplyGlass(bool discreet)
    {
        int level = discreet ? Prefs.DiscreetVisibility : -1;
        appliedLevel = Prefs.GlassLevel;
        var stroke = level switch { -1 or 3 => NormalStroke, 2 => DiscreetStroke, 1 => FaintStroke, _ => Brushes.Transparent };
        var fill = GlassFill(level);
        foreach (var p in GlassPanels())
        {
            if (discreet) p.SetShadow(0);
            else if (p == pill || p == bar || p == card) p.SetShadow(0.16, 30, 8);
            else if (p is PillButton) p.SetShadow(0.08, 12, 3);
            else p.SetShadow(0);
            if (p.BorderBrush != stroke) p.BorderBrush = stroke;
            if (p is PillButton pb) pb.SetNormal(fill);
            else if (p.Background != fill) p.Background = fill;
        }
        var effect = level == 0 ? Halo : null;
        if (column.Effect != effect) column.Effect = effect;
    }

    private void SetTransparent(bool on)
    {
        if (transparent == on) return;
        transparent = on;
        if (xid != 0) X11.SetClickThrough(xid, on);
    }

    private void Layout()
    {
        var a = anchor;
        var (_, work, scale) = Native.MonitorAt(a.X, a.Y);
        if (RenderScaling > 0 && IsVisible) scale = RenderScaling;
        bool left = a.X + (HudMetrics.Normal.Width + 24 + 14) * scale > work.Right;
        bool up = a.Y + 500 * scale > work.Bottom;
        if (state.GrowsLeft != left) state.GrowsLeft = left;
        if (state.GrowsUp != up) state.GrowsUp = up;

        var size = ClientSize;
        double w = size.Width * scale, h = size.Height * scale, p = Inset * scale;
        int x = (int)Math.Round(left ? a.X + p - w : a.X - p);
        int y = (int)Math.Round(up ? a.Y + p - h : a.Y - p);
        if (Position.X != x || Position.Y != y) Position = new PixelPoint(x, y);
    }

    private void FocusField()
    {
        Dispatcher.UIThread.Post(async () =>
        {
            await Task.Delay(50);
            if (!state.CanType) return;
            field.Focus();
            field.CaretIndex = (field.Text ?? "").Length;
        }, DispatcherPriority.Input);
    }

    private void Send()
    {
        var q = (field.Text ?? "").Replace("\r\n", "\n").Trim();
        // En pause, Entrée sans texte reprend simplement la tâche.
        if (q.Length == 0 && !state.AgentPaused) return;
        actions.Submit(q);
    }

    // MARK: - Rendu

    private void OnStateChanged(string name)
    {
        switch (name)
        {
            case nameof(AppState.Levels):
                wave.Update(state.Levels);
                smallWave.Update(state.Levels);
                return;
            case nameof(AppState.FocusField):
                if (IsKey) FocusField();
                return;
            case nameof(AppState.CopyFlash):
                Flash();
                return;
            case nameof(AppState.BubbleClickable):
            case nameof(AppState.Typed):
                QueueUpdate();
                return;
        }
        QueueUpdate();
    }

    private void QueueUpdate()
    {
        if (updateQueued) return;
        updateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            updateQueued = false;
            Update();
        }, DispatcherPriority.Normal);
    }

    private async void Flash()
    {
        int gen = ++copiedGeneration;
        copied = true;
        Update();
        await Task.Delay(1200);
        if (gen != copiedGeneration) return;
        copied = false;
        Update();
    }

    private static void Vis(Control el, bool on) => el.IsVisible = on;

    /// Info-bulle mémorisée, montrée seulement hors du mode discret.
    private void Tip(Control c, string? text)
    {
        tips[c] = text;
        ToolTip.SetTip(c, state.Discreet || string.IsNullOrEmpty(text) ? null : text);
    }

    private void ApplyTips()
    {
        bool discreet = state.Discreet;
        foreach (var (c, t) in tips) ToolTip.SetTip(c, discreet || string.IsNullOrEmpty(t) ? null : t);
    }

    private void Update()
    {
        var s = state;
        var m = HudMetrics.For(s);
        bool discreet = s.Discreet;
        var corner = new RelativePoint(s.GrowsLeft ? 1 : 0, s.GrowsUp ? 1 : 0, RelativeUnit.Relative);
        var hAlign = s.GrowsLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left;

        // Orientation autour du curseur.
        column.HorizontalAlignment = hAlign;
        column.VerticalAlignment = s.GrowsUp ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        column.ItemsH = hAlign;
        column.Spacing = discreet ? 6 : 10;
        column.Margin = new Thickness(s.GrowsLeft ? 0 : 14, s.GrowsUp ? 0 : 20, s.GrowsLeft ? 14 : 0, s.GrowsUp ? 20 : 0);
        foreach (var c in column.Children) c.HorizontalAlignment = hAlign;
        bool headFirst = column.Children.IndexOf(bar) == 0;
        if (s.GrowsUp == headFirst)
        {
            column.Children.Clear();
            if (s.GrowsUp) { column.Children.Add(quickRow); column.Children.Add(card); column.Children.Add(cmdHint); column.Children.Add(attachRow); column.Children.Add(bar); column.Children.Add(pill); }
            else { column.Children.Add(bar); column.Children.Add(pill); column.Children.Add(attachRow); column.Children.Add(cmdHint); column.Children.Add(quickRow); column.Children.Add(card); }
        }

        // Écoute.
        Anim.Show(pill, s.Phase == Phase.Listening, corner, 0.6);
        recDot.Fill = s.AgentArmed ? AppTheme.AccentBrush : AppTheme.Frozen(AppTheme.Red);
        recDot.Width = recDot.Height = discreet ? 6 : 7;
        Vis(smallWave, discreet);
        Vis(wave, !discreet && s.Transcript.Length == 0);
        Vis(transcript, !discreet && s.Transcript.Length > 0);
        transcript.Text = s.Transcript;
        Vis(pillAgent, s.AgentArmed && !discreet);
        pill.Padding = discreet ? new Thickness(10, 6, 10, 6) : new Thickness(14, 10, 14, 10);

        // Barre de chat.
        Anim.Show(bar, s.Phase.IsOpen(), corner, 0.6);
        bar.Width = m.Width;
        bar.Height = double.NaN;
        bar.MinHeight = m.BarHeight;
        bar.CornerRadius = new CornerRadius(m.BarHeight / 2);
        bar.Padding = new Thickness(m.BarInset, 6, m.BarInset, 6);
        field.MaxHeight = m.Font * 1.45 * 6;
        Grid.SetColumn(leading, s.GrowsLeft ? 2 : 0);
        Grid.SetColumn(trailing, s.GrowsLeft ? 0 : 2);
        Vis(orb, !discreet);
        Vis(discreetDot, discreet);
        bool busy = s.Phase == Phase.Thinking || s.AgentRunning;
        orb.Speed = busy ? 1.2 : s.IsStreaming ? 0.6 : 0.18;
        orb.Level = s.Phase == Phase.Listening && s.Levels.Length > 0 ? s.Levels[^1] : 0;
        discreetDot.Opacity = busy || s.IsStreaming ? 0.35 : 0.75;

        bool canType = s.CanType;
        var text = field.Text ?? "";
        Vis(field, canType);
        Vis(placeholder, canType && text.Length == 0);
        Vis(questionLabel, !canType);
        questionLabel.Text = s.Question;
        field.FontSize = placeholder.FontSize = questionLabel.FontSize = m.Font;
        if (text != s.Typed) { field.Text = s.Typed; field.CaretIndex = s.Typed.Length; text = s.Typed; }
        placeholder.Text = s.AgentPaused ? "En pause · une précision ? (Entrée pour reprendre)"
            : s.AgentArmed && s.AgentCanResume ? "Nouvelle consigne pour l'agent (il garde le contexte)…"
            : s.AgentArmed ? "Que dois-je faire ?"
            : s.Phase == Phase.Answering && !s.BubbleClickable ? "Maj-clic ici pour une question de suivi…"
            : s.Phase == Phase.Answering || s.FollowUp ? "Question de suivi…" : "Demande-moi ce que tu vois…";

        Vis(privateGlyph, s.PrivateMode && !discreet);
        Vis(humanizeBtn, canType && !discreet && !s.AgentPaused);
        Vis(attachBtn, canType && !discreet && !s.AgentPaused);
        attachBtn.Width = attachBtn.Height = 26;
        Vis(agentBtn, canType);
        Vis(sendBtn, canType);
        Vis(spinner, !canType);
        SetToggle(humanizeBtn, humanizeGlyph, s.Humanize);
        tips[humanizeBtn] = s.Humanize ? "Humanize activé : réponses courtes et naturelles, écrites comme par quelqu'un"
            : "Activer Humanize (réponses courtes, naturelles, un peu approximatives)";
        SetToggle(agentBtn, agentGlyph, s.AgentArmed);
        agentBtn.Width = agentBtn.Height = discreet ? 22 : 26;
        agentGlyph.FontSize = (discreet ? 10 : 11.5) * 1.25;
        tips[agentBtn] = s.AgentArmed ? "Mode Agent activé : je ferai la tâche avec ta souris et ton clavier" : "Activer le mode Agent";
        bool empty = text.Trim().Length == 0 && !s.AgentPaused;
        double sendSize = discreet ? 22 : 28;
        sendBtn.Width = sendBtn.Height = sendSize;
        sendBtn.CornerRadius = new CornerRadius(sendSize / 2);
        sendBtn.Background = empty ? AppTheme.Fill(discreet ? 0.05 : 0.08) : discreet ? AppTheme.Fill(0.14) : AppTheme.SendGradient();
        sendGlyph.Foreground = empty ? AppTheme.TertiaryBrush : discreet ? AppTheme.PrimaryBrush : Brushes.White;
        sendGlyph.FontSize = (discreet ? 10 : 12) * 1.25;

        // Pièces jointes de la prochaine question.
        RebuildAttachments(m);
        ApplyGlass(discreet);
        Anim.Show(attachRow, s.Attachments.Count > 0 && (s.Phase == Phase.Listening || s.CanType), corner, 0.96);
        attachRow.MaxWidth = m.Width;
        attachRow.HorizontalAlignment = hAlign;

        // Aide des commandes « / ».
        bool slash = canType && s.Typed.StartsWith('/') && !discreet;
        Anim.Show(cmdHint, slash, corner, 0.96);
        if (slash)
        {
            bool known = BackgroundAgent.Command(s.Typed) != null || "/bg".StartsWith(s.Typed.Trim(), StringComparison.OrdinalIgnoreCase);
            cmdHintGlyph.Text = known ? Icons.Clock : Icons.Info;
            cmdHintText.Text = known
                ? "/bg tâche : l'agent la fait en arrière-plan (commandes, fichiers, web), sans toucher à ta souris ni à ton écran. Tu continues ce que tu fais."
                : "Commande inconnue. /bg tâche : l'agent la fait en arrière-plan.";
        }

        // Actions rapides, ou carte de réponse.
        bool showQuick = s.Phase == Phase.Typing && s.Typed.Length == 0 && !s.AgentArmed && !discreet && s.Attachments.Count == 0;
        Anim.Show(quickRow, showQuick, corner, 0.96);
        quickRow.ItemsH = hAlign;
        if (s.Selection is string sel)
        {
            var flat = sel.Replace("\r", "").Replace("\n", " ");
            selectionText.Text = $"« {(flat.Length > 48 ? flat[..48] + "…" : flat)} »";
        }
        Vis(selectionCapsule, s.Selection != null);
        for (int i = 0; i < quickButtons.Count; i++)
        {
            var a = QuickActionExt.All[i];
            tips[quickButtons[i]] = s.Selection != null ? $"{a.Title()} la sélection" : $"{a.Title()} ce qui est sous le curseur";
        }

        Anim.Show(card, !showQuick && s.Phase.ShowsCard(), corner, 0.94);
        card.Width = m.Width;
        card.CornerRadius = new CornerRadius(m.Radius);
        card.Padding = new Thickness(m.CardPadding, discreet ? 10 : 16, m.CardPadding, discreet ? 10 : 16);
        cardStack.Spacing = discreet ? 8 : 12;

        Vis(cardQuestion, s.Question.Length > 0 && canType && !discreet);
        cardQuestion.Text = s.Question;

        // Journal de l'agent.
        Vis(agentLog, s.IsAgentTask);
        if (s.IsAgentTask)
        {
            int n = s.AgentSteps.Count;
            agentTitle.Text = (s.AgentPaused ? "En pause · " : s.AgentRunning ? "Agent · " : "Tâche terminée · ") + $"{n} action{(n > 1 ? "s" : "")}";
            Vis(autoBadgeBox, s.AgentAuto && s.AgentRunning);
            tips[autoBadgeBox] = "Mode automatique : l'agent agit sans demander. " +
                (Command.CloseBubble.ShortcutLabel() is string l ? $"{l} pour l'arrêter." : "");
            Vis(stopAgent, s.AgentRunning);
            tips[stopAgent] = Command.StopAgent.HelpText() + " — la conversation est gardée pour le relancer";
            Vis(pauseAgent, s.AgentRunning || s.AgentCanResume);
            pauseAgent.Text = s.AgentPaused ? "Reprendre" : s.AgentRunning ? "Pause" : "Relancer";
            tips[pauseAgent] = (s.AgentPaused ? "Reprendre la tâche" : s.AgentRunning ? "Mettre en pause : tu reprends la main" : "Relancer l'agent avec toute la conversation")
                + (Command.PauseAgent.ShortcutLabel() is string pl ? $" ({pl})" : "");
            Vis(steps, !discreet);
            var recent = s.AgentSteps.Skip(Math.Max(0, n - 4)).ToList();
            steps.Children.Clear();
            for (int i = 0; i < recent.Count; i++)
            {
                bool isLast = i == recent.Count - 1 && s.AgentRunning;
                var g = AppTheme.Glyph(recent[i].Symbol, 11, isLast ? AppTheme.AccentBrush : AppTheme.SecondaryBrush);
                g.Width = 16;
                var t = AppTheme.Text(recent[i].Text, 12.5, brush: isLast ? AppTheme.PrimaryBrush : AppTheme.SecondaryBrush);
                t.MaxWidth = m.Width - 2 * m.CardPadding - 30;
                steps.Children.Add(AppTheme.Row(8, g, t));
            }
        }

        // Contenu selon la phase.
        bool lookOnly = s.Phase == Phase.Answering && !s.AgentRunning && s.Answer.Length == 0 && s.FinalAnswer == null && s.PointCount > 0;
        Vis(thinking, s.Phase == Phase.Thinking);
        thinking.Text = s.Activity ?? (s.IsAgentTask ? "Je prépare la tâche…"
            : s.FrameCount > 1 ? $"J'analyse {s.FrameCount} captures…" : "J'analyse ton écran…");
        Vis(errorRow, s.Phase == Phase.Error);
        errorText.Text = s.ErrorMessage ?? "Erreur inconnue";
        errorText.MaxWidth = m.Width - 2 * m.CardPadding - 24;
        Vis(narration, s.Phase == Phase.Answering && s.AgentRunning && !s.AgentPaused && s.Narration.Length > 0);
        Vis(pausedRow, s.AgentPaused);
        pausedText.Text = "Tu as la main. Écris une précision si tu veux, puis Entrée"
            + (Command.PauseAgent.ShortcutLabel() is string rk ? $" ou {rk}" : "") + " pour reprendre.";
        narration.Text = s.Narration;
        Vis(lookRow, lookOnly);
        Vis(answerScroll, s.Phase == Phase.Answering && !s.AgentRunning && !lookOnly);
        answerScroll.MaxHeight = m.MaxAnswerHeight;

        Vis(finalBox, s.FinalAnswer != null);
        if ((finalText.Text ?? "") != (s.FinalAnswer ?? "")) finalText.Text = s.FinalAnswer ?? "";
        finalText.FontSize = discreet ? 13 : 15;
        finalBox.Padding = discreet ? new Thickness(9, 7, 9, 7) : new Thickness(12, 10, 12, 10);
        finalBox.CornerRadius = new CornerRadius(discreet ? 9 : 12);
        // Invisible : pas même un encadré autour de la réponse pure.
        bool bare = discreet && Prefs.DiscreetVisibility == 0;
        finalBox.Background = bare ? Brushes.Transparent : discreet ? AppTheme.Fill(copied ? 0.1 : 0.04) : AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, copied ? 0.16 : 0.08));
        finalBox.BorderBrush = bare ? Brushes.Transparent : discreet ? AppTheme.Fill(0.1) : AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.35));
        Vis(finalCopy, !s.IsStreaming);
        finalCopyGlyph.Text = copied ? Icons.Check : Icons.Copy;
        var copyColor = copied ? AppTheme.Frozen(AppTheme.Green) : AppTheme.AccentBrush;
        finalCopyGlyph.Foreground = finalCopyLabel.Foreground = copyColor;
        finalCopy.SetNormal(AppTheme.Frozen(AppTheme.WithAlpha(copied ? AppTheme.Green : AppTheme.Accent, 0.13)));
        finalCopyLabel.Text = copied ? "Copié" : Command.CopyAnswer.ShortcutLabel() ?? "Copier";
        Vis(finalCopyLabel, !discreet);
        tips[finalCopy] = Command.CopyAnswer.HelpText();

        Vis(markdown, s.Answer.Length > 0);
        markdown.FontSize = discreet ? 12.5 : 13.5;
        markdown.Markdown = s.Answer;
        Vis(activityShimmer, s.Activity != null && s.IsStreaming);
        activityShimmer.Text = s.Activity ?? "";
        Vis(noteText, s.Note != null);
        noteText.Text = s.Note ?? "";

        // Validation.
        Vis(approvalBar, s.PendingApproval != null);
        approvalText.Text = s.PendingApproval ?? "";
        tips[approvalText] = string.IsNullOrEmpty(s.PendingApproval) ? null : s.PendingApproval;
        allowLabel.Text = Command.ApproveAction.ShortcutLabel() is string al ? $"Autoriser  {al}" : "Autoriser";

        // Pied.
        Vis(footer, canType && !discreet);
        var meta = new List<string> { s.ModelName };
        if (s.FrameCount > 0 && !s.IsAgentTask) meta.Add($"{s.FrameCount} capture{(s.FrameCount > 1 ? "s" : "")}");
        if (s.SentAttachments > 0) meta.Add($"{s.SentAttachments} pièce{(s.SentAttachments > 1 ? "s" : "")} jointe{(s.SentAttachments > 1 ? "s" : "")}");
        if (s.PrivateMode) meta.Add("privé");
        if (s.Humanize) meta.Add("humanize");
        footerMeta.Text = string.Join(" · ", meta.Where(x => x.Length > 0));
        Vis(clickHint, !s.BubbleClickable && clickThrough);
        bool answering = s.Phase == Phase.Answering && !s.IsAgentTask;
        Vis(insertBtn, answering);
        Vis(copyBtn, answering);
        tips[insertBtn] = Command.InsertAnswer.HelpText();
        tips[copyBtn] = Command.CopyAnswer.HelpText();
        copyBtn.Symbol = copied ? Icons.Check : Icons.Copy;
        tips[newBtn] = Command.NewConversation.HelpText();
        tips[closeBtn] = Command.CloseBubble.HelpText();

        // Info-bulles : aucune en mode discret.
        ApplyTips();
    }

    private static void SetToggle(SmoothBorder b, TextBlock g, bool on)
    {
        g.Foreground = on ? AppTheme.AccentBrush : AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Primary, 0.62 * 0.7));
        b.Background = on ? AppTheme.Frozen(AppTheme.WithAlpha(AppTheme.Accent, 0.16)) : Brushes.Transparent;
    }
}
