using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace IntelligentCursor;

public static class Program
{
    public const string VersionTag = "IntelligentCursor-Windows";

    [STAThread]
    public static void Main(string[] args)
    {
        // Vérification d'une mise à jour : l'exécutable téléchargé écrit son identité puis s'arrête.
        if (args.Length == 2 && args[0] == "--print-version")
        {
            try { System.IO.File.WriteAllText(args[1], $"{VersionTag} {Updater.CurrentVersion}"); } catch { }
            return;
        }

        // Une seule instance : relancer l'app ouvre simplement les réglages de celle qui tourne.
        using var mutex = new Mutex(true, "IntelligentCursor.Windows.SingleInstance", out bool first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "IntelligentCursor.Windows.Show");
        if (!first)
        {
            showSignal.Set();
            return;
        }
        var app = new App(showSignal);
        app.Run();
    }
}

internal sealed class App : Application
{
    private readonly EventWaitHandle showSignal;
    private readonly AppState state = new();
    private Assistant assistant = null!;
    private SilentQuestion silent = null!;
    private HotkeyMonitor hotkeys = null!;
    private WinForms.NotifyIcon? tray;
    private SettingsWindow? settings;
    private HistoryWindow? history;
    private bool balloonOpensHistory;
    private WinForms.ToolStripMenuItem backgroundItem = null!;
    private WinForms.ToolStripMenuItem statusLine = null!, discreetItem = null!, privateItem = null!, humanizeItem = null!,
        agentItem = null!, agentAutoItem = null!;

    public App(EventWaitHandle showSignal)
    {
        this.showSignal = showSignal;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, e) =>
        {
            Log.Error("Exception non gérée (interface)", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Log.Error("Exception non gérée", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Tâche non observée", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Info($"Démarrage — Intelligent Cursor {Updater.CurrentVersion}, Windows {Environment.OSVersion.Version}");
        // Sécurité : le Mode Agent n'est jamais réactivé tout seul au lancement.
        Prefs.AgentMode = false;

        hotkeys = new HotkeyMonitor();
        assistant = new Assistant(state);
        silent = new SilentQuestion(state);
        assistant.OpenSettings = () => ShowSettings(intelligence: !ProviderInfo.HasCredentials);
        assistant.Notify = (title, text) =>
        {
            balloonOpensHistory = true;
            tray?.ShowBalloonTip(8000, title, text, WinForms.ToolTipIcon.None);
        };

        hotkeys.OnHoldStart = assistant.HoldStarted;
        hotkeys.OnHoldEnd = assistant.HoldEnded;
        hotkeys.OnHoldCancel = assistant.HoldCancelled;
        hotkeys.OnTap = assistant.Tapped;
        hotkeys.OnMouseDown = (x, y) =>
        {
            silent.MouseDown(x, y);
            assistant.OutsideClick(x, y);
        };
        hotkeys.OnCommand = Perform;
        // Contextes actifs : une commande n'est interceptée que si elle a un sens à cet instant
        // (Fermer quand la bulle est visible, Copier quand une réponse est affichée…).
        state.Changed += name =>
        {
            if (name is nameof(AppState.Phase) or nameof(AppState.IsStreaming) or nameof(AppState.Answer)
                or nameof(AppState.FinalAnswer) or nameof(AppState.PendingApproval) or nameof(AppState.AgentRunning)
                or nameof(AppState.AgentPaused) or nameof(AppState.AgentCanResume) or nameof(AppState.SilentActive)) UpdateScopes();
        };
        Prefs.Changed += key =>
        {
            if (key is PrefKey.Shortcut or PrefKey.Bindings) KeyConfig.Shared.Reload();
            if (key is PrefKey.SilentEnabled) { UpdateScopes(); if (!Prefs.SilentEnabled) silent.Cancel(); }
        };

        UpdateScopes();
        SetupTray();
        if (!hotkeys.Start()) Log.Error("Le raccourci global n'a pas pu être installé");

        // Une 2e instance lancée → on montre les réglages de celle-ci.
        var listener = new Thread(() =>
        {
            while (true)
            {
                showSignal.WaitOne();
                Dispatcher.BeginInvoke(() => ShowSettings());
            }
        }) { IsBackground = true, Name = "Instance unique" };
        listener.Start();

        Updater.Shared.Start();
        if (!ProviderInfo.HasCredentials) ShowSettings(intelligence: true);
        else
        {
            tray?.ShowBalloonTip(4000, "Intelligent Cursor est prêt",
                $"Maintiens {KeyConfig.Shared.Trigger.Label} pour parler, double-appuie pour écrire.", WinForms.ToolTipIcon.None);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        hotkeys.Stop();
        if (tray != null) { tray.Visible = false; tray.Dispose(); }
        Updater.Shared.InstallOnQuitIfReady();
        Log.Info("Arrêt");
        base.OnExit(e);
    }

    private void UpdateScopes()
    {
        var scopes = new HashSet<CommandScope> { CommandScope.Global };
        if (state.Phase != Phase.Idle || state.SilentActive) scopes.Add(CommandScope.Bubble);
        if (state.Phase == Phase.Answering && !state.IsStreaming && (state.Answer.Length > 0 || state.FinalAnswer != null))
            scopes.Add(CommandScope.Answer);
        if (state.PendingApproval != null) scopes.Add(CommandScope.Approval);
        if (state.AgentRunning || state.AgentPaused || (state.AgentCanResume && state.Phase != Phase.Idle)) scopes.Add(CommandScope.Agent);
        if (Prefs.SilentEnabled) scopes.Add(CommandScope.Silent);
        hotkeys.Scopes = scopes;
    }

    // MARK: - Zone de notification

    private void SetupTray()
    {
        System.Drawing.Icon icon;
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AppIcon.ico");
            icon = s != null ? new System.Drawing.Icon(s, 32, 32) : System.Drawing.SystemIcons.Application;
        }
        catch { icon = System.Drawing.SystemIcons.Application; }

        var menu = new WinForms.ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        statusLine = new WinForms.ToolStripMenuItem("");
        statusLine.Click += (_, _) => { if (!hotkeys.IsRunning) ShowSettings(); };
        menu.Items.Add(statusLine);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(Item("Poser une question écrite", AskTyped));
        menu.Items.Add(Item("Nouvelle conversation", () => assistant.NewConversation()));
        menu.Items.Add(Item("Historique…", OpenHistory));
        backgroundItem = Item("Arrêter les tâches en arrière-plan", () => BackgroundAgent.Shared.StopAll());
        menu.Items.Add(backgroundItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        discreetItem = Item("Mode discret", ToggleDiscreet);
        privateItem = Item("Mode privé", TogglePrivate);
        humanizeItem = Item("Humanize", ToggleHumanize);
        agentItem = Item("Mode Agent (jusqu'à fermeture)", ToggleAgentMode);
        agentAutoItem = Item("Agent : agir sans demander", () => Prefs.AgentConfirm = !Prefs.AgentConfirm);
        menu.Items.AddRange([discreetItem, privateItem, humanizeItem, agentItem, agentAutoItem]);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(Item("Réglages…", () => ShowSettings()));
        menu.Items.Add(Item("Rechercher des mises à jour…", CheckUpdates));
        menu.Items.Add(Item("Quitter Intelligent Cursor", Shutdown));
        menu.Opening += (_, _) => RefreshMenu();

        tray = new WinForms.NotifyIcon
        {
            Icon = icon,
            Text = "Intelligent Cursor",
            ContextMenuStrip = menu,
            Visible = true,
        };
        // Clic gauche : le même menu (comme dans la barre des menus du Mac).
        tray.MouseUp += (_, e) =>
        {
            if (e.Button != WinForms.MouseButtons.Left) return;
            typeof(WinForms.NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(tray, null);
        };
        // La bulle « prêt » mène aux réglages ; celle d'une tâche en arrière-plan, à l'Historique.
        tray.BalloonTipClicked += (_, _) => { if (balloonOpensHistory) OpenHistory(); else ShowSettings(); };
    }

    private WinForms.ToolStripMenuItem Item(string title, Action action)
    {
        var i = new WinForms.ToolStripMenuItem(title);
        i.Click += (_, _) => Dispatcher.BeginInvoke(action);
        return i;
    }

    /// Indique en haut du menu si le raccourci fonctionne réellement.
    private void RefreshMenu()
    {
        discreetItem.Checked = Prefs.Discreet;
        privateItem.Checked = Prefs.PrivateMode;
        humanizeItem.Checked = Prefs.Humanize;
        agentItem.Checked = Prefs.AgentMode;
        agentAutoItem.Checked = !Prefs.AgentConfirm;
        int bg = BackgroundAgent.Shared.Count;
        backgroundItem.Visible = bg > 0;
        backgroundItem.Text = $"Arrêter {(bg > 1 ? $"les {bg} tâches" : "la tâche")} en arrière-plan";
        var keys = KeyConfig.Shared.Trigger.Label;
        statusLine.Text = hotkeys.IsRunning ? $"✓  Raccourci actif : {keys}" : "⚠  Raccourci inactif : ouvrir les réglages…";
        statusLine.Enabled = !hotkeys.IsRunning;
    }

    private async void AskTyped()
    {
        // Laisse le menu se fermer avant de capturer l'écran.
        await Task.Delay(250);
        assistant.Tapped();
    }

    private async void CheckUpdates()
    {
        ShowSettings();
        await Updater.Shared.Check(true);
    }

    private void ToggleDiscreet() { Prefs.Discreet = !Prefs.Discreet; state.Discreet = Prefs.Discreet; }
    private void TogglePrivate() { Prefs.PrivateMode = !Prefs.PrivateMode; state.PrivateMode = Prefs.PrivateMode; }
    private void ToggleHumanize() { Prefs.Humanize = !Prefs.Humanize; state.Humanize = Prefs.Humanize; }
    private void ToggleAgentMode()
    {
        Prefs.AgentMode = !Prefs.AgentMode;
        if (state.Phase == Phase.Typing) state.AgentArmed = Prefs.AgentMode;
    }

    /// Exécute une commande clavier (Réglages › Commandes).
    private void Perform(Command c)
    {
        Log.Info($"Commande : {c.Key()}");
        switch (c)
        {
            case Command.CopyAnswer: assistant.CopyAnswer(); break;
            case Command.InsertAnswer: assistant.InsertAnswer(); break;
            case Command.NewConversation: assistant.NewConversation(); break;
            case Command.CloseBubble: if (!silent.Cancel()) assistant.Escape(); break;
            case Command.SilentAsk: silent.Trigger(); break;
            case Command.ApproveAction: assistant.ReturnKey(); break;
            case Command.PauseAgent: assistant.PauseOrResumeAgent(); break;
            case Command.StopAgent: assistant.StopAgent(); break;
            case Command.OpenBar: assistant.OpenTypingBar(); break;
            case Command.OpenHistory: OpenHistory(); break;
            case Command.OpenSettings: ShowSettings(); break;
            case Command.ToggleHumanize:
                ToggleHumanize(); Toast.Show(Prefs.Humanize ? "Humanize activé" : "Humanize désactivé", c.Symbol()); break;
            case Command.ToggleDiscreet:
                ToggleDiscreet(); Toast.Show(Prefs.Discreet ? "Mode discret activé" : "Mode discret désactivé", c.Symbol()); break;
            case Command.TogglePrivate:
                TogglePrivate(); Toast.Show(Prefs.PrivateMode ? "Mode privé activé" : "Mode privé désactivé", c.Symbol()); break;
            case Command.ToggleAgentMode:
                ToggleAgentMode(); Toast.Show(Prefs.AgentMode ? "Mode Agent activé" : "Mode Agent désactivé", c.Symbol()); break;
            default:
                if (c.Quick() is QuickAction q) assistant.QuickFromHotkey(q);
                break;
        }
    }

    private void OpenHistory()
    {
        if (history == null)
        {
            history = new HistoryWindow(ResumeConversation);
            history.Closed += (_, _) => history = null;
        }
        Bring(history);
    }

    /// « Reprendre la conversation » depuis l'Historique : la fenêtre se ferme (le clavier revient à l'app
    /// d'avant, la capture montre ce qu'il y a dessous), puis la bulle s'ouvre au curseur.
    private async void ResumeConversation(HistoryEntry entry)
    {
        history?.Close();
        await Task.Delay(250);
        assistant.ResumeConversation(entry);
    }

    private void ShowSettings(bool intelligence = false)
    {
        if (settings == null)
        {
            settings = new SettingsWindow(() => hotkeys.IsRunning, RetryHook);
            settings.Closed += (_, _) => settings = null;
        }
        else if (intelligence) settings.ShowIntelligence();
        Bring(settings);
    }

    private void RetryHook()
    {
        hotkeys.Stop();
        hotkeys.Start();
    }

    private static void Bring(Window w)
    {
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(w).Handle);
    }
}
