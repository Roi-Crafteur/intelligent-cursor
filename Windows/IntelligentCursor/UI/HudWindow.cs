using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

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
/// Grande fenêtre transparente fixe, dont un coin intérieur est posé sur la pointe de la souris ; invisible des
/// captures d'écran, jamais activée par un clic, et « traversante » : la souris passe à travers sauf si Maj est
/// maintenue (ou si la barre a le clavier).
internal sealed class HudWindow : Window
{
    public const double W = 640, H = 780, Inset = 44;

    private readonly AppState state;
    private readonly HudActions actions;
    private nint hwnd;
    private Native.POINT anchor;
    private bool follow, interactive, clickThrough = true, passThrough, transparent = true;
    private nint previousForeground;
    private readonly DispatcherTimer timer;
    private int hideGeneration;
    private bool updateQueued;
    private bool copied;
    private int copiedGeneration;

    // Verre « caméléon » du mode discret (voir Backdrop).
    private bool excludedFromCapture;
    private BitmapSource? backdrop;
    private bool backdropBusy, backdropDirty;
    private long lastBackdrop;
    private readonly Dictionary<Border, Rect> backdropRects = new();
    private static readonly Brush NormalFill = Theme.GlassFill, NormalStroke = Theme.GlassStroke;
    private static readonly Brush DiscreetStroke = Theme.Frozen(Theme.Dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
    private static readonly Brush DiscreetFallback = Backdrop.Fallback(Theme.Dark);

    // Éléments
    private readonly Grid root;
    private readonly Stack column;
    // Écoute
    private readonly Border pill;
    private readonly Ellipse recDot;
    private readonly Waveform wave = new(22), smallWave = new(8);
    private readonly TextBlock transcript;
    private readonly TextBlock pillAgent;
    // Barre de chat
    private readonly Border bar;
    private readonly Grid barGrid;
    private readonly Grid leading;
    private readonly Orb orb;
    private readonly Ellipse discreetDot;
    private readonly Grid fieldBox;
    private readonly TextBox field;
    private readonly TextBlock placeholder, questionLabel;
    private readonly Stack trailing;
    private readonly TextBlock privateGlyph;
    private readonly Border humanizeBtn, agentBtn, sendBtn, attachBtn;
    private readonly TextBlock humanizeGlyph, agentGlyph, sendGlyph;
    // Pièces jointes
    private readonly WrapPanel attachRow = new();
    private List<Attachment> shownAttachments = new();
    private readonly Spinner spinner = new(16);
    // Actions rapides
    private readonly Stack quickRow;
    private readonly Border cmdHint;
    private readonly TextBlock cmdHintText, cmdHintGlyph;
    private readonly Border selectionCapsule;
    private readonly TextBlock selectionText;
    private readonly List<Border> quickButtons = new();
    // Carte de réponse
    private readonly Border card;
    private readonly TextBlock cardQuestion;
    private readonly Stack agentLog;
    private readonly TextBlock agentTitle, autoBadge;
    private readonly Border autoBadgeBox;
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
    private readonly Border finalBox;
    private readonly TextBox finalText;
    private readonly PillButton finalCopy;
    private readonly TextBlock finalCopyGlyph, finalCopyLabel;
    private readonly MarkdownView markdown = new();
    private readonly ShimmerText activityShimmer = new();
    private readonly TextBlock noteText;
    private readonly Border approvalBar;
    private readonly TextBlock approvalText, allowLabel;
    private readonly DockPanel footer;
    private readonly TextBlock footerMeta, clickHint;
    private readonly IconButton insertBtn, copyBtn, newBtn, closeBtn;

    public HudWindow(AppState state, HudActions actions)
    {
        this.state = state;
        this.actions = actions;
        Title = "Intelligent Cursor";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = W;
        Height = H;
        Left = -10000;
        Top = -10000;
        FontFamily = Theme.Font;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        // MARK: Pastille d'écoute
        recDot = new Ellipse { Width = 7, Height = 7, Fill = Theme.Frozen(Theme.Red), VerticalAlignment = VerticalAlignment.Center };
        transcript = Theme.Text("", 13.5, FontWeights.Medium, wrap: true);
        transcript.MaxWidth = 300;
        transcript.MaxHeight = 13.5 * 1.4 * 2;
        transcript.TextTrimming = TextTrimming.CharacterEllipsis;
        transcript.VerticalAlignment = VerticalAlignment.Center;
        smallWave.RenderTransform = new ScaleTransform(0.7, 0.7);
        smallWave.RenderTransformOrigin = new Point(0.5, 0.5);
        pillAgent = Theme.Glyph(Icons.Agent, 11, Theme.AccentBrush);
        pillAgent.ToolTip = "Mode Agent : je ferai la tâche moi-même";
        var pillRow = Theme.Row(10, recDot, wave, smallWave, transcript, pillAgent);
        foreach (FrameworkElement c in pillRow.Children) c.VerticalAlignment = VerticalAlignment.Center;
        pill = Theme.Glass(pillRow, 100, padding: new Thickness(14, 10, 14, 10));

        // MARK: Barre de chat
        orb = new Orb(22);
        discreetDot = new Ellipse
        {
            Width = 9, Height = 9,
            Fill = new LinearGradientBrush(Theme.Aurora[0], Theme.Aurora[1], 90),
            VerticalAlignment = VerticalAlignment.Center,
        };
        leading = new Grid { VerticalAlignment = VerticalAlignment.Center };
        leading.Children.Add(orb);
        leading.Children.Add(discreetDot);

        field = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Theme.PrimaryBrush,
            CaretBrush = Theme.AccentBrush,
            SelectionBrush = Theme.AccentBrush,
            FontFamily = Theme.Font,
            FontSize = 14.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            FocusVisualStyle = null,
            // Plusieurs lignes : la barre grandit (jusqu'à 6 lignes, puis défilement).
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            ToolTip = "Entrée pour envoyer · Maj+Entrée pour aller à la ligne · /bg tâche pour la faire en arrière-plan",
        };
        field.TextChanged += (_, _) =>
        {
            if (state.Typed != field.Text) state.Typed = field.Text;
            QueueUpdate();
        };
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            // Maj+Entrée (ou Ctrl+Entrée) : nouvelle ligne au point d'insertion.
            if ((Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0)
            {
                int at = field.SelectionStart;
                field.SelectedText = "\r\n";
                field.SelectionLength = 0;
                field.CaretIndex = at + 2;
            }
            else Send();
        };
        field.PreviewMouseLeftButtonDown += (_, _) => { if (!IsKey) MakeKey(); };
        placeholder = Theme.Text("", 14.5, brush: Theme.TertiaryBrush);
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        questionLabel = Theme.Text("", 14.5, brush: Theme.SecondaryBrush);
        questionLabel.VerticalAlignment = VerticalAlignment.Center;
        fieldBox = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        fieldBox.Children.Add(placeholder);
        fieldBox.Children.Add(field);
        fieldBox.Children.Add(questionLabel);

        privateGlyph = Theme.Glyph(Icons.EyeOff, 11, Theme.TertiaryBrush);
        privateGlyph.ToolTip = "Mode privé : rien n'est enregistré";
        (humanizeBtn, humanizeGlyph) = RoundToggle(Icons.Scribble, () => actions.ToggleHumanize());
        (agentBtn, agentGlyph) = RoundToggle(Icons.Agent, () => actions.ToggleAgent());
        (attachBtn, _) = RoundToggle(Icons.Attach, () => { });
        attachBtn.ToolTip = "Joindre des fichiers ou un dossier (ou glisse-les sur la bulle)";
        var attachMenu = new ContextMenu();
        var pickFiles = new MenuItem { Header = "Fichiers…" };
        pickFiles.Click += (_, _) => PickAttachments(folder: false);
        var pickFolder = new MenuItem { Header = "Dossier…" };
        pickFolder.Click += (_, _) => PickAttachments(folder: true);
        attachMenu.Items.Add(pickFiles);
        attachMenu.Items.Add(pickFolder);
        attachBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; attachMenu.PlacementTarget = attachBtn; attachMenu.IsOpen = true; };
        sendGlyph = Theme.Glyph(Icons.Up, 12);
        sendGlyph.FontWeight = FontWeights.Bold;
        sendBtn = new SmoothBorder { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Child = sendGlyph, Cursor = Cursors.Hand };
        sendBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; Send(); };
        trailing = Theme.Row(6, privateGlyph, attachBtn, humanizeBtn, agentBtn, sendBtn, spinner);
        foreach (FrameworkElement c in trailing.Children) c.VerticalAlignment = VerticalAlignment.Center;
        trailing.VerticalAlignment = VerticalAlignment.Center;

        barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barGrid.Children.Add(leading);
        barGrid.Children.Add(fieldBox);
        barGrid.Children.Add(trailing);
        Grid.SetColumn(fieldBox, 1);
        bar = Theme.Glass(barGrid, 100);

        // MARK: Actions rapides
        selectionText = Theme.Text("", 11, brush: Theme.SecondaryBrush);
        selectionCapsule = Theme.Glass(Theme.Row(5, Theme.Glyph(Icons.Quote, 10), selectionText), 100, shadow: false,
            padding: new Thickness(10, 5, 10, 5));
        selectionCapsule.ToolTip = "Texte sélectionné : il sera joint à ta question.";
        var buttons = new Stack(Orientation.Horizontal, 6);
        foreach (var a in QuickActionExt.All)
        {
            var qa = a;
            var content = Theme.Row(6, Theme.Glyph(a.Symbol(), 11.5, Theme.PrimaryBrush), Theme.Text(a.Title(), 12, FontWeights.Medium));
            var btn = new PillButton(content, () => actions.Quick(qa), Theme.GlassFill, Theme.Frozen(Theme.Dark ? Color.FromArgb(0xF0, 0x34, 0x34, 0x3C) : Colors.White))
            {
                BorderBrush = Theme.GlassStroke,
                BorderThickness = new Thickness(1),
            };
            btn.SetShadow(0.08, 12, 3);
            quickButtons.Add(btn);
            buttons.Children.Add(btn);
        }
        quickRow = Theme.Column(7, selectionCapsule, buttons);

        // Aide des commandes « / » tapées dans la barre.
        cmdHintGlyph = Theme.Glyph(Icons.Clock, 12, Theme.AccentBrush);
        cmdHintText = Theme.Text("", 11.5, FontWeights.Medium, Theme.SecondaryBrush, wrap: true);
        cmdHintText.MaxWidth = HudMetrics.Normal.Width - 50;
        var hintRow = Theme.Row(7, cmdHintGlyph, cmdHintText);
        cmdHintGlyph.VerticalAlignment = VerticalAlignment.Top;
        cmdHint = Theme.Glass(hintRow, 14, shadow: false, padding: new Thickness(12, 8, 12, 8));
        cmdHint.Width = HudMetrics.Normal.Width;

        // MARK: Carte de réponse
        cardQuestion = Theme.Text("", 12, FontWeights.Medium, Theme.SecondaryBrush, wrap: true);
        cardQuestion.MaxHeight = 12 * 1.4 * 2;
        cardQuestion.TextTrimming = TextTrimming.CharacterEllipsis;

        agentTitle = Theme.Text("", 11.5, FontWeights.SemiBold, Theme.SecondaryBrush);
        autoBadge = Theme.Text("AUTO", 9.5, FontWeights.Bold, Theme.AccentBrush);
        autoBadgeBox = new SmoothBorder { Child = autoBadge, CornerRadius = new CornerRadius(100), Background = Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.14)), Padding = new Thickness(5, 1, 5, 1.5), VerticalAlignment = VerticalAlignment.Center };
        stopAgent = Theme.Text("Arrêter", 11.5, FontWeights.SemiBold, Theme.Frozen(Theme.Red));
        stopAgent.Cursor = Cursors.Hand;
        stopAgent.MouseLeftButtonUp += (_, e) => { e.Handled = true; actions.StopAgent(); };
        pauseAgent = Theme.Text("Pause", 11.5, FontWeights.SemiBold, Theme.AccentBrush);
        pauseAgent.Cursor = Cursors.Hand;
        pauseAgent.MouseLeftButtonUp += (_, e) => { e.Handled = true; actions.PauseAgent(); };
        var agentHeader = new DockPanel { LastChildFill = false };
        var agentLeft = Theme.Row(6, Theme.Glyph(Icons.Agent, 11, Theme.AccentBrush), agentTitle, autoBadgeBox);
        foreach (FrameworkElement c in agentLeft.Children) c.VerticalAlignment = VerticalAlignment.Center;
        var agentRight = Theme.Row(12, pauseAgent, stopAgent);
        DockPanel.SetDock(agentLeft, Dock.Left);
        DockPanel.SetDock(agentRight, Dock.Right);
        agentHeader.Children.Add(agentLeft);
        agentHeader.Children.Add(agentRight);
        steps = new Stack(Orientation.Vertical, 6);
        agentLog = Theme.Column(6, agentHeader, steps);
        pausedText = Theme.Text("", 12.5, brush: Theme.SecondaryBrush, wrap: true);
        pausedText.MaxWidth = HudMetrics.Normal.Width - 2 * HudMetrics.Normal.CardPadding - 24;
        pausedRow = Theme.Row(8, Theme.Glyph(Icons.Pause, 12, Theme.AccentBrush), pausedText);

        errorText = Theme.Text("", 13.5, wrap: true);
        errorRow = Theme.Row(8, Theme.Glyph(Icons.Warning, 13, Theme.Frozen(Theme.Orange)), errorText);
        errorText.MaxWidth = HudMetrics.Normal.Width - 2 * HudMetrics.Normal.CardPadding - 24;

        narration = Theme.Text("", 12.5, brush: Theme.SecondaryBrush, wrap: true);
        narration.MaxHeight = 12.5 * 1.4 * 3;
        narration.TextTrimming = TextTrimming.CharacterEllipsis;

        lookRow = Theme.Row(6, Theme.Glyph(Icons.Agent, 12), Theme.Text("Regarde à l'écran", 13.5, FontWeights.Medium, Theme.SecondaryBrush));

        // Réponse pure : champ sélectionnable + bouton Copier.
        finalText = new TextBox
        {
            IsReadOnly = true,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Theme.PrimaryBrush,
            SelectionBrush = Theme.AccentBrush,
            FontFamily = Theme.Font,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0),
            FocusVisualStyle = null,
            Cursor = Cursors.IBeam,
            VerticalAlignment = VerticalAlignment.Center,
        };
        finalCopyGlyph = Theme.Glyph(Icons.Copy, 10, Theme.AccentBrush);
        finalCopyLabel = Theme.Text("Copier", 10.5, FontWeights.SemiBold, Theme.AccentBrush);
        finalCopy = new PillButton(Theme.Row(4, finalCopyGlyph, finalCopyLabel), () => actions.Copy(),
            Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.13)), Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.22)), new Thickness(7, 4, 7, 4))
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
            Background = Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.08)),
            BorderBrush = Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.35)),
            BorderThickness = new Thickness(1),
        };

        noteText = Theme.Text("", 11, brush: Theme.SecondaryBrush, wrap: true);
        var answerBody = Theme.Column(10, finalBox, markdown, activityShimmer, noteText);
        answerScroll = new SmoothScrollViewer
        {
            Content = answerBody,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 360,
            Focusable = false,
        };
        markdown.ContextMenu = CopyMenu();

        // Validation d'une action de l'agent.
        approvalText = Theme.Text("", 13, FontWeights.Medium, wrap: true);
        approvalText.MaxHeight = 13 * 1.4 * 8; // une commande à approuver doit rester lisible
        approvalText.TextTrimming = TextTrimming.CharacterEllipsis;
        var stopBtn = SmallButton("Arrêter", () => actions.Approve(Decision.Stop));
        var allAllow = SmallButton("Tout autoriser", () => actions.Approve(Decision.AllowAll));
        var menuArrow = SmallButton("▾", () => { });
        var allMenu = new ContextMenu();
        var forTask = new MenuItem { Header = "Pour cette tâche" };
        forTask.Click += (_, _) => actions.Approve(Decision.AllowAll);
        var always = new MenuItem { Header = "Toujours (mode automatique)" };
        always.Click += (_, _) => actions.Approve(Decision.Always);
        allMenu.Items.Add(forTask);
        allMenu.Items.Add(always);
        menuArrow.Click = () => { allMenu.PlacementTarget = menuArrow; allMenu.IsOpen = true; };
        allAllow.ToolTip = "Clic : pour cette tâche · Flèche : toujours, sans plus jamais demander";
        allowLabel = Theme.Text("Autoriser", 12, FontWeights.SemiBold, Brushes.White);
        var allowBtn = new PillButton(allowLabel, () => actions.Approve(Decision.Allow), Theme.AccentBrush,
            Theme.Frozen(Color.FromRgb(0x7A, 0x60, 0xF0)), new Thickness(12, 5, 12, 5)) { CornerRadius = new CornerRadius(7) };
        var approvalButtons = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(stopBtn, Dock.Left);
        approvalButtons.Children.Add(stopBtn);
        var rightButtons = Theme.Row(6, allAllow, menuArrow, allowBtn);
        DockPanel.SetDock(rightButtons, Dock.Right);
        approvalButtons.Children.Add(rightButtons);
        var approvalHead = Theme.Row(8, Theme.Glyph(Icons.Hand, 13, Theme.Frozen(Theme.Orange)), approvalText);
        approvalText.MaxWidth = HudMetrics.Normal.Width - 80;
        approvalBar = new SmoothBorder
        {
            Child = Theme.Column(10, approvalHead, approvalButtons),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(12),
            Background = Theme.Frozen(Theme.WithAlpha(Theme.Orange, 0.1)),
            BorderBrush = Theme.Frozen(Theme.WithAlpha(Theme.Orange, 0.3)),
            BorderThickness = new Thickness(1),
        };

        // Pied de carte.
        footerMeta = Theme.Text("", 11, brush: Theme.TertiaryBrush);
        clickHint = Theme.Text(" · Maj pour cliquer", 11, brush: Theme.TertiaryBrush);
        clickHint.ToolTip = "La bulle laisse passer la souris : maintiens Maj pour cliquer dessus.";
        insertBtn = new IconButton(Icons.Insert, "", () => actions.Insert());
        copyBtn = new IconButton(Icons.Copy, "", () => actions.Copy());
        newBtn = new IconButton(Icons.Refresh, "", () => actions.NewConversation());
        closeBtn = new IconButton(Icons.Close, "", () => actions.Close());
        var footerButtons = Theme.Row(4, insertBtn, copyBtn, newBtn, closeBtn);
        var footerLeft = Theme.Row(0, footerMeta, clickHint);
        footerLeft.VerticalAlignment = VerticalAlignment.Center;
        footer = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(footerLeft, Dock.Left);
        DockPanel.SetDock(footerButtons, Dock.Right);
        footer.Children.Add(footerLeft);
        footer.Children.Add(footerButtons);

        var cardStack = Theme.Column(12, cardQuestion, agentLog, thinking, errorRow, narration, pausedRow, lookRow, answerScroll, approvalBar, footer);
        card = Theme.Glass(cardStack, 22, padding: new Thickness(18, 16, 18, 16));

        attachRow.Orientation = Orientation.Horizontal;
        column = new Stack(Orientation.Vertical, 10, bar, pill, attachRow, cmdHint, quickRow, card);
        root = new Grid { Margin = new Thickness(Inset) };
        root.Children.Add(column);
        Content = root;

        foreach (FrameworkElement el in new FrameworkElement[] { pill, bar, attachRow, cmdHint, quickRow, card }) el.Visibility = Visibility.Collapsed;

        // Glisser-déposer de fichiers ou de dossiers sur la bulle.
        AllowDrop = true;
        DragEnter += OnDrag;
        DragOver += OnDrag;
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0 || !AcceptsFiles) return;
            e.Handled = true;
            actions.Attach(files);
            if (state.CanType) MakeKey();
        };

        state.Changed += OnStateChanged;
        timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) => Tick();
        SourceInitialized += (_, _) => Setup();
        Deactivated += (_, _) => Native.SetExStyle(hwnd, Native.WS_EX_NOACTIVATE, 0);
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Layout, DispatcherPriority.Background);
        Update();
    }

    private bool AcceptsFiles => state.Phase is Phase.Listening || state.CanType;

    private void OnDrag(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && AcceptsFiles ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void PickAttachments(bool folder)
    {
        bool? ok;
        string[] picked;
        if (folder)
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Multiselect = true, Title = "Joindre un dossier" };
            ok = d.ShowDialog(this);
            picked = d.FolderNames;
        }
        else
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Joindre des fichiers" };
            ok = d.ShowDialog(this);
            picked = d.FileNames;
        }
        if (ok == true && picked.Length > 0) actions.Attach(picked);
        if (state.CanType) MakeKey();
    }

    private void RebuildAttachments(HudMetrics m)
    {
        if (shownAttachments.SequenceEqual(state.Attachments)) return;
        shownAttachments = state.Attachments.ToList();
        attachRow.Children.Clear();
        foreach (var a in shownAttachments)
        {
            var item = a;
            var name = Theme.Text(a.Name.Length > 28 ? a.Name[..27] + "…" : a.Name, 11.5, FontWeights.Medium);
            var remove = Theme.Glyph(Icons.Close, 8.5, Theme.TertiaryBrush);
            remove.Cursor = Cursors.Hand;
            remove.Margin = new Thickness(2, 0, 0, 0);
            remove.ToolTip = "Retirer";
            remove.MouseLeftButtonUp += (_, e) => { e.Handled = true; actions.RemoveAttachment(item); };
            var row = Theme.Row(6, Theme.Glyph(a.Glyph, 11, Theme.AccentBrush), name, remove);
            foreach (FrameworkElement c in row.Children) c.VerticalAlignment = VerticalAlignment.Center;
            var chip = Theme.Glass(row, 100, shadow: false, padding: new Thickness(10, 5, 9, 5));
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.ToolTip = a.Path;
            attachRow.Children.Add(chip);
        }
    }

    private static (Border, TextBlock) RoundToggle(string glyph, Action click)
    {
        var g = Theme.Glyph(glyph, 11.5);
        var b = new SmoothBorder { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Child = g, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return (b, g);
    }

    private static PillButton SmallButton(string title, Action click) =>
        new(Theme.Text(title, 12, FontWeights.Medium), click, Theme.Fill(0.08), Theme.Fill(0.14), new Thickness(11, 5, 11, 5))
        {
            CornerRadius = new CornerRadius(7),
            BorderBrush = Theme.Fill(0.1),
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

    private void Setup()
    {
        hwnd = new WindowInteropHelper(this).Handle;
        Native.SetExStyle(hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT, Native.WS_EX_APPWINDOW);
        transparent = true;
        // Invisible des captures d'écran (les nôtres comprises) : Claude voit ce qu'il y a dessous.
        excludedFromCapture = Native.SetWindowDisplayAffinity(hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        if (!excludedFromCapture)
            Log.Info("Exclusion des captures indisponible (Windows 10 2004 ou plus récent requis)");
    }

    // MARK: - API

    public bool IsKey => hwnd != 0 && Native.GetForegroundWindow() == hwnd;
    public bool IsMeasured => column.ActualWidth > 2 && column.ActualHeight > 2;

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
        var fg = Native.GetForegroundWindow();
        if (fg != 0 && fg != hwnd) previousForeground = fg;
    }

    public void Present(bool following, bool interactive, bool key = false)
    {
        hideGeneration++;
        anchor = Native.Cursor;
        follow = following;
        this.interactive = interactive;
        clickThrough = Prefs.ClickThrough;
        root.BeginAnimation(OpacityProperty, null);
        root.Opacity = 1;
        if (!IsVisible) Show();
        SetTransparent(true);
        Layout();
        // Mode discret : le fond sous la bulle est capturé tout de suite (pas de flash d'un fond uni).
        if (state.Discreet) CaptureBackdropNow();
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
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
        if (hwnd == 0) return;
        RememberForeground();
        Native.SetExStyle(hwnd, 0, Native.WS_EX_NOACTIVATE);
        Native.ForceForeground(hwnd);
        Activate();
        FocusField();
    }

    /// Rend le clavier à l'app au premier plan (sinon les frappes de l'agent iraient dans la bulle).
    public void ReleaseKey()
    {
        Native.SetExStyle(hwnd, Native.WS_EX_NOACTIVATE, 0);
        if (!IsKey) return;
        if (previousForeground != 0 && Native.IsWindow(previousForeground)) Native.SetForegroundWindow(previousForeground);
    }

    public new void Hide()
    {
        follow = false;
        interactive = false;
        SetTransparent(true);
        if (IsKey) ReleaseKey();
        int gen = ++hideGeneration;
        // Laisse l'animation de fermeture se jouer.
        root.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(200)));
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(350);
            if (gen != hideGeneration) return;
            timer.Stop();
            base.Hide();
        });
    }

    /// Le point (pixels écran) est-il sur du contenu visible ?
    public bool Contains(int x, int y)
    {
        if (!IsVisible || column.ActualWidth < 2) return false;
        try
        {
            var a = column.PointToScreen(new Point(0, 0));
            var b = column.PointToScreen(new Point(column.ActualWidth, column.ActualHeight));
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
        // Bouton gauche enfoncé hors de la bulle (fichiers glissés depuis l'Explorateur) : elle doit pouvoir les recevoir.
        bool dragging = AcceptsFiles && Native.IsDown(0x01) && !IsKey;
        bool clickable = !clickThrough || IsKey || Native.IsDown(Vk.Shift) || dragging;
        if (interactive && state.BubbleClickable != clickable) state.BubbleClickable = clickable;
        bool wantsMouse = interactive && !passThrough && clickable && Contains(m.X, m.Y);
        SetTransparent(!wantsMouse);
        if (state.Discreet) TickBackdrop();
    }

    // MARK: - Verre caméléon (mode discret)

    private IEnumerable<Border> GlassPanels() => new Border[] { pill, bar, card }.Concat(attachRow.Children.OfType<Border>());

    /// Style des panneaux : verre normal (fond clair translucide, ombre) ou discret (fond capturé, sans ombre).
    private void ApplyGlass(bool discreet)
    {
        foreach (var p in GlassPanels())
        {
            bool chip = p.Parent == attachRow;
            if (p is SmoothBorder sb)
            {
                if (discreet || chip) sb.SetShadow(0);
                else sb.SetShadow(0.16, 30, 8);
            }
            var stroke = discreet ? DiscreetStroke : NormalStroke;
            if (p.BorderBrush != stroke) p.BorderBrush = stroke;
            if (!discreet && p.Background != NormalFill) p.Background = NormalFill;
        }
        if (discreet) UpdateBackdropBrushes();
        else backdropRects.Clear();
    }

    /// Recapture régulière (le contenu dessous change : défilement, vidéo…), et tout de suite après un déplacement.
    private void TickBackdrop()
    {
        if (!excludedFromCapture) { UpdateBackdropBrushes(); return; }
        long now = Environment.TickCount64;
        if (!backdropBusy && (now - lastBackdrop > (backdropDirty ? 80 : 350)))
        {
            backdropBusy = true;
            backdropDirty = false;
            lastBackdrop = now;
            if (!Native.GetWindowRect(hwnd, out var r)) { backdropBusy = false; return; }
            bool dark = Theme.Dark;
            Task.Run(() => Backdrop.Capture(r, dark)).ContinueWith(t =>
            {
                backdropBusy = false;
                if (t.IsCompletedSuccessfully && t.Result is BitmapSource img && state.Discreet) { backdrop = img; backdropRects.Clear(); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        UpdateBackdropBrushes();
    }

    private void CaptureBackdropNow()
    {
        if (!excludedFromCapture || hwnd == 0 || !Native.GetWindowRect(hwnd, out var r)) return;
        if (Backdrop.Capture(r, Theme.Dark) is BitmapSource img) { backdrop = img; backdropRects.Clear(); }
        lastBackdrop = Environment.TickCount64;
        backdropDirty = false;
    }

    /// Place l'image capturée sous chaque panneau, alignée sur l'écran (y compris pendant les animations d'échelle).
    private void UpdateBackdropBrushes()
    {
        foreach (var p in GlassPanels())
        {
            if (p.Visibility != Visibility.Visible) continue;
            if (backdrop == null || !excludedFromCapture)
            {
                if (p.Background != DiscreetFallback) p.Background = DiscreetFallback;
                continue;
            }
            Rect r;
            try { r = TransformToDescendant(p)?.TransformBounds(new Rect(0, 0, W, H)) ?? Rect.Empty; }
            catch (InvalidOperationException) { continue; }
            if (r.IsEmpty) continue;
            if (backdropRects.TryGetValue(p, out var old) && Math.Abs(old.X - r.X) < 0.25 && Math.Abs(old.Y - r.Y) < 0.25
                && Math.Abs(old.Width - r.Width) < 0.25 && Math.Abs(old.Height - r.Height) < 0.25) continue;
            backdropRects[p] = r;
            p.Background = Backdrop.Brush(backdrop, r);
        }
    }

    private void SetTransparent(bool on)
    {
        if (hwnd == 0 || transparent == on) return;
        transparent = on;
        if (on) Native.SetExStyle(hwnd, Native.WS_EX_TRANSPARENT, 0);
        else Native.SetExStyle(hwnd, 0, Native.WS_EX_TRANSPARENT);
    }

    private void Layout()
    {
        if (hwnd == 0) return;
        var a = anchor;
        var (_, work, scale) = Native.MonitorAt(a.X, a.Y);
        bool left = a.X + (HudMetrics.Normal.Width + 24 + 14) * scale > work.Right;
        bool up = a.Y + 500 * scale > work.Bottom;
        if (state.GrowsLeft != left) state.GrowsLeft = left;
        if (state.GrowsUp != up) state.GrowsUp = up;

        double w = W * scale, h = H * scale, p = Inset * scale;
        int x = (int)Math.Round(left ? a.X + p - w : a.X - p);
        int y = (int)Math.Round(up ? a.Y + p - h : a.Y - p);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        backdropDirty = true;
    }

    private void FocusField()
    {
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(50);
            if (!state.CanType) return;
            field.Focus();
            Keyboard.Focus(field);
            field.CaretIndex = field.Text.Length;
        }, DispatcherPriority.Input);
    }

    private void Send()
    {
        var q = field.Text.Replace("\r\n", "\n").Trim();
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
        Dispatcher.BeginInvoke(() =>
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

    private static void Vis(UIElement el, bool on) => el.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    private void Update()
    {
        var s = state;
        var m = HudMetrics.For(s);
        bool discreet = s.Discreet;
        var corner = new Point(s.GrowsLeft ? 1 : 0, s.GrowsUp ? 1 : 0);
        var hAlign = s.GrowsLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left;

        // Orientation autour du curseur.
        column.HorizontalAlignment = hAlign;
        column.VerticalAlignment = s.GrowsUp ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        column.ItemsH = hAlign;
        column.Spacing = discreet ? 6 : 10;
        column.Margin = new Thickness(s.GrowsLeft ? 0 : 14, s.GrowsUp ? 0 : 20, s.GrowsLeft ? 14 : 0, s.GrowsUp ? 20 : 0);
        foreach (FrameworkElement c in column.Children) c.HorizontalAlignment = hAlign;
        bool headFirst = column.Children.IndexOf(bar) == 0;
        if (s.GrowsUp == headFirst)
        {
            column.Children.Clear();
            if (s.GrowsUp) { column.Children.Add(quickRow); column.Children.Add(card); column.Children.Add(cmdHint); column.Children.Add(attachRow); column.Children.Add(bar); column.Children.Add(pill); }
            else { column.Children.Add(bar); column.Children.Add(pill); column.Children.Add(attachRow); column.Children.Add(cmdHint); column.Children.Add(quickRow); column.Children.Add(card); }
        }

        // Écoute.
        Anim.Show(pill, s.Phase == Phase.Listening, corner, 0.6);
        recDot.Fill = s.AgentArmed ? Theme.AccentBrush : Theme.Frozen(Theme.Red);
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
        Vis(field, canType);
        Vis(placeholder, canType && field.Text.Length == 0);
        Vis(questionLabel, !canType);
        questionLabel.Text = s.Question;
        field.FontSize = placeholder.FontSize = questionLabel.FontSize = m.Font;
        if (field.Text != s.Typed) { field.Text = s.Typed; field.CaretIndex = field.Text.Length; }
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
        humanizeBtn.ToolTip = s.Humanize ? "Humanize activé : réponses courtes et naturelles, écrites comme par quelqu'un"
            : "Activer Humanize (réponses courtes, naturelles, un peu approximatives)";
        SetToggle(agentBtn, agentGlyph, s.AgentArmed);
        agentBtn.Width = agentBtn.Height = discreet ? 22 : 26;
        agentGlyph.FontSize = discreet ? 10 : 11.5;
        agentBtn.ToolTip = s.AgentArmed ? "Mode Agent activé : je ferai la tâche avec ta souris et ton clavier" : "Activer le mode Agent";
        bool empty = field.Text.Trim().Length == 0 && !s.AgentPaused;
        double sendSize = discreet ? 22 : 28;
        sendBtn.Width = sendBtn.Height = sendSize;
        sendBtn.CornerRadius = new CornerRadius(sendSize / 2);
        sendBtn.Background = empty ? Theme.Fill(discreet ? 0.05 : 0.08) : discreet ? Theme.Fill(0.14) : Theme.SendGradient();
        sendGlyph.Foreground = empty ? Theme.TertiaryBrush : discreet ? Theme.PrimaryBrush : Brushes.White;
        sendGlyph.FontSize = discreet ? 10 : 12;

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
            quickButtons[i].ToolTip = s.Selection != null ? $"{a.Title()} la sélection" : $"{a.Title()} ce qui est sous le curseur";
        }

        Anim.Show(card, !showQuick && s.Phase.ShowsCard(), corner, 0.94);
        card.Width = m.Width;
        card.CornerRadius = new CornerRadius(m.Radius);
        card.Padding = new Thickness(m.CardPadding, discreet ? 10 : 16, m.CardPadding, discreet ? 10 : 16);
        ((Stack)card.Child).Spacing = discreet ? 8 : 12;

        Vis(cardQuestion, s.Question.Length > 0 && canType && !discreet);
        cardQuestion.Text = s.Question;

        // Journal de l'agent.
        Vis(agentLog, s.IsAgentTask);
        if (s.IsAgentTask)
        {
            int n = s.AgentSteps.Count;
            agentTitle.Text = (s.AgentPaused ? "En pause · " : s.AgentRunning ? "Agent · " : "Tâche terminée · ") + $"{n} action{(n > 1 ? "s" : "")}";
            Vis(autoBadgeBox, s.AgentAuto && s.AgentRunning);
            autoBadgeBox.ToolTip = "Mode automatique : l'agent agit sans demander. " +
                (Command.CloseBubble.ShortcutLabel() is string l ? $"{l} pour l'arrêter." : "");
            Vis(stopAgent, s.AgentRunning);
            stopAgent.ToolTip = Command.StopAgent.HelpText() + " — la conversation est gardée pour le relancer";
            Vis(pauseAgent, s.AgentRunning || s.AgentCanResume);
            pauseAgent.Text = s.AgentPaused ? "Reprendre" : s.AgentRunning ? "Pause" : "Relancer";
            pauseAgent.ToolTip = (s.AgentPaused ? "Reprendre la tâche" : s.AgentRunning ? "Mettre en pause : tu reprends la main" : "Relancer l'agent avec toute la conversation")
                + (Command.PauseAgent.ShortcutLabel() is string pl ? $" ({pl})" : "");
            Vis(steps, !discreet);
            var recent = s.AgentSteps.Skip(Math.Max(0, n - 4)).ToList();
            steps.Children.Clear();
            for (int i = 0; i < recent.Count; i++)
            {
                bool isLast = i == recent.Count - 1 && s.AgentRunning;
                var g = Theme.Glyph(recent[i].Symbol, 11, isLast ? Theme.AccentBrush : Theme.SecondaryBrush);
                g.Width = 16;
                var t = Theme.Text(recent[i].Text, 12.5, brush: isLast ? Theme.PrimaryBrush : Theme.SecondaryBrush);
                t.MaxWidth = m.Width - 2 * m.CardPadding - 30;
                steps.Children.Add(Theme.Row(8, g, t));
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
        if (finalText.Text != (s.FinalAnswer ?? "")) finalText.Text = s.FinalAnswer ?? "";
        finalText.FontSize = discreet ? 13 : 15;
        finalBox.Padding = discreet ? new Thickness(9, 7, 9, 7) : new Thickness(12, 10, 12, 10);
        finalBox.CornerRadius = new CornerRadius(discreet ? 9 : 12);
        finalBox.Background = discreet ? Theme.Fill(copied ? 0.1 : 0.04) : Theme.Frozen(Theme.WithAlpha(Theme.Accent, copied ? 0.16 : 0.08));
        finalBox.BorderBrush = discreet ? Theme.Fill(0.1) : Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.35));
        Vis(finalCopy, !s.IsStreaming);
        finalCopyGlyph.Text = copied ? Icons.Check : Icons.Copy;
        var copyColor = copied ? Theme.Frozen(Theme.Green) : Theme.AccentBrush;
        finalCopyGlyph.Foreground = finalCopyLabel.Foreground = copyColor;
        finalCopy.SetNormal(Theme.Frozen(Theme.WithAlpha(copied ? Theme.Green : Theme.Accent, 0.13)));
        finalCopyLabel.Text = copied ? "Copié" : Command.CopyAnswer.ShortcutLabel() ?? "Copier";
        Vis(finalCopyLabel, !discreet);
        finalCopy.ToolTip = Command.CopyAnswer.HelpText();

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
        approvalText.ToolTip = string.IsNullOrEmpty(s.PendingApproval) ? null : s.PendingApproval;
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
        insertBtn.SetHelp(Command.InsertAnswer.HelpText());
        copyBtn.SetHelp(Command.CopyAnswer.HelpText());
        copyBtn.Symbol = copied ? Icons.Check : Icons.Copy;
        newBtn.SetHelp(Command.NewConversation.HelpText());
        closeBtn.SetHelp(Command.CloseBubble.HelpText());
    }

    private static void SetToggle(Border b, TextBlock g, bool on)
    {
        g.Foreground = on ? Theme.AccentBrush : Theme.Frozen(Theme.WithAlpha(((SolidColorBrush)Theme.SecondaryBrush).Color, 0.7));
        b.Background = on ? Theme.Frozen(Theme.WithAlpha(Theme.Accent, 0.16)) : Brushes.Transparent;
    }
}
