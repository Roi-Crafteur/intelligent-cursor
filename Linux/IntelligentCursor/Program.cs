using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace IntelligentCursor;

public static class Program
{
    public const string VersionTag = "IntelligentCursor-Linux";

    private static string SocketPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } d && Directory.Exists(d) ? d : Path.GetTempPath(),
        $"intelligent-cursor-{Libc.GetEuid()}.sock");

    [STAThread]
    public static int Main(string[] args)
    {
        // Vérification d'une mise à jour : l'exécutable téléchargé écrit son identité puis s'arrête.
        if (args.Length == 2 && args[0] == "--print-version")
        {
            try { File.WriteAllText(args[1], $"{VersionTag} {Updater.CurrentVersion}"); } catch { }
            return 0;
        }
        if (args.Length > 0 && args[0] is "--version" or "-v")
        {
            Console.WriteLine($"Intelligent Cursor {Updater.CurrentVersion}");
            return 0;
        }
        if (args.Length > 0 && args[0] is "--help" or "-h")
        {
            Console.WriteLine("""
                Intelligent Cursor — assistant au curseur

                  intelligent-cursor            lance l'app (ou ouvre les réglages si elle tourne déjà)
                  intelligent-cursor --tap      ouvre la barre de chat (à lier à un raccourci du bureau)
                  intelligent-cursor --listen   commence / termine une question à voix haute
                  intelligent-cursor --silent   question silencieuse
                  intelligent-cursor --settings ouvre les réglages
                """);
            return 0;
        }
#if DEBUG
        // Tests (version de développement seulement) : frappe et presse-papiers sans interface.
        if (args.Length == 2 && args[0] == "--diag-type")
        {
            Thread.Sleep(1500);
            InputController.Type(args[1]).GetAwaiter().GetResult();
            Thread.Sleep(300);
            Console.WriteLine($"backend={InputController.BackendLabel}");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--diag-clip")
        {
            Console.WriteLine($"set={ClipboardHelper.SetText(args[1])}");
            Thread.Sleep(200);
            Console.WriteLine($"get={ClipboardHelper.GetText()}");
            var snap = ClipboardHelper.Snapshot();
            Console.WriteLine($"snapshot={string.Join(",", snap?.Keys.ToArray() ?? [])}");
            Thread.Sleep(int.Parse(Environment.GetEnvironmentVariable("CLIP_HOLD") ?? "4000"));
            return 0;
        }
#endif
        string command = args.FirstOrDefault() switch
        {
            "--tap" => "tap",
            "--listen" => "listen",
            "--silent" => "silent",
            "--settings" => "show",
            _ => "show",
        };

        // Une seule instance : relancer l'app transmet la commande à celle qui tourne.
        if (Send(command)) return 0;
        if (command != "show")
        {
            Console.Error.WriteLine("Intelligent Cursor ne tourne pas.");
            return 1;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Log.Error("PLANTAGE", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Tâche non observée", e.Exception);
            e.SetObserved();
        };
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Console.Error.WriteLine("Aucun affichage X11/XWayland (DISPLAY non défini) : lance l'app depuis ta session graphique.");
            return 1;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<LinuxApp>()
        .UsePlatformDetect()
        .With(new X11PlatformOptions { EnableIme = true, WmClass = "intelligent-cursor" })
        .LogToTrace();

    private static bool Send(string command)
    {
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(SocketPath));
            s.Send(Encoding.UTF8.GetBytes(command + "\n"));
            return true;
        }
        catch { return false; }
    }

    /// Écoute les commandes des instances suivantes.
    internal static void Listen(Action<string> handle)
    {
        try
        {
            var path = SocketPath;
            if (File.Exists(path)) File.Delete(path);   // reste d'une instance arrêtée brutalement
            var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            server.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            server.Listen(4);
            new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using var c = server.Accept();
                        var buf = new byte[256];
                        int n = c.Receive(buf);
                        var cmd = Encoding.UTF8.GetString(buf, 0, Math.Max(0, n)).Trim();
                        Dispatcher.UIThread.Post(() => handle(cmd));
                    }
                    catch (Exception e) { Log.Error("Instance unique", e); Thread.Sleep(500); }
                }
            }) { IsBackground = true, Name = "Instance unique" }.Start();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { File.Delete(path); } catch { } };
        }
        catch (Exception e) { Log.Error("Instance unique", e); }
    }
}

internal sealed class LinuxApp : Application
{
    private static LinuxApp? current;
    private Window? screensHost;

    /// Écrans (positions en pixels physiques, échelle de l'interface).
    public static Screens? Screens => current?.screensHost?.Screens;

    /// Icône de l'app sur disque (notifications).
    public static string? IconPath { get; private set; }

    public static void Quit()
    {
        if (current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime l) l.Shutdown();
        else Environment.Exit(0);
    }

    private readonly AppState state = new();
    private Assistant assistant = null!;
    private SilentQuestion silent = null!;
    private HotkeyMonitor hotkeys = null!;
    private TrayIcon? tray;
    private SettingsWindow? settings;
    private HistoryWindow? history;
    private NativeMenuItem statusLine = null!, backgroundItem = null!, discreetItem = null!, privateItem = null!, humanizeItem = null!,
        agentItem = null!, agentAutoItem = null!;

    public override void Initialize()
    {
        current = this;
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Default;
        Name = "Intelligent Cursor";
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        desktop.ShutdownRequested += (_, _) => OnExit();
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error("Exception non gérée (interface)", e.Exception);
            e.Handled = true;
        };

        Log.Info($"Démarrage — Intelligent Cursor {Updater.CurrentVersion}, {LinuxSetup.Distribution}, {LinuxSetup.SessionLabel}");
        Theme.Init();
        screensHost = new Window { Width = 1, Height = 1, ShowInTaskbar = false, SystemDecorations = SystemDecorations.None };
        IconPath = WriteIcon();

        // Sécurité : le Mode Agent n'est jamais réactivé tout seul au lancement.
        Prefs.AgentMode = false;

        hotkeys = new HotkeyMonitor();
        assistant = new Assistant(state);
        silent = new SilentQuestion(state);
        assistant.OpenSettings = () => ShowSettings(intelligence: !ProviderInfo.HasCredentials);
        assistant.Notify = (title, text) => _ = DBus.Notify(title, text);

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

        // Une de nos fenêtres a-t-elle le clavier ? (enregistrement des raccourcis)
        var focusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        focusTimer.Tick += (_, _) => HotkeyMonitor.OursActive = desktop.Windows.Any(w => w.IsActive);
        focusTimer.Start();

        UpdateScopes();
        SetupTray();
        if (!hotkeys.Start()) Log.Error("Le raccourci global n'a pas pu être installé");
        Program.Listen(HandleCommand);

        Updater.Shared.Start();
        if (!ProviderInfo.HasCredentials || Os.IsWayland && !LinuxSetup.CanReadInput) ShowSettings(intelligence: !ProviderInfo.HasCredentials);
        else
            _ = DBus.Notify("Intelligent Cursor est prêt",
                $"Maintiens {KeyConfig.Shared.Trigger.Label} pour parler, double-appuie pour écrire.");
    }

    private void OnExit()
    {
        hotkeys.Stop();
        Updater.Shared.InstallOnQuitIfReady();
        Log.Info("Arrêt");
    }

    private void HandleCommand(string cmd)
    {
        switch (cmd)
        {
            case "tap": assistant.Tapped(); break;
            case "listen":
                if (state.Phase == Phase.Listening) assistant.HoldEnded(); else assistant.HoldStarted();
                break;
            case "silent": if (Prefs.SilentEnabled) silent.Trigger(); break;
            default: ShowSettings(); break;
        }
    }

    private static string? WriteIcon()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "IntelligentCursor");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "icon.png");
            using var s = AssetLoader.Open(new Uri("avares://intelligent-cursor/Assets/AppIcon.png"));
            using var f = File.Create(path);
            s.CopyTo(f);
            return path;
        }
        catch { return null; }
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

    // MARK: Zone de notification (StatusNotifierItem)

    private void SetupTray()
    {
        var menu = new NativeMenu();
        statusLine = new NativeMenuItem("");
        statusLine.Click += (_, _) => { if (!hotkeys.IsRunning) ShowSettings(); };
        menu.Add(statusLine);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item("Poser une question écrite", AskTyped));
        menu.Add(Item("Nouvelle conversation", () => assistant.NewConversation()));
        menu.Add(Item("Historique…", OpenHistory));
        backgroundItem = Item("Arrêter les tâches en arrière-plan", () => BackgroundAgent.Shared.StopAll());
        menu.Add(backgroundItem);
        menu.Add(new NativeMenuItemSeparator());
        discreetItem = Check("Mode discret", ToggleDiscreet);
        privateItem = Check("Mode privé", TogglePrivate);
        humanizeItem = Check("Humanize", ToggleHumanize);
        agentItem = Check("Mode Agent (jusqu'à fermeture)", ToggleAgentMode);
        agentAutoItem = Check("Agent : agir sans demander", () => Prefs.AgentConfirm = !Prefs.AgentConfirm);
        foreach (var i in new[] { discreetItem, privateItem, humanizeItem, agentItem, agentAutoItem }) menu.Add(i);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item("Réglages…", () => ShowSettings()));
        menu.Add(Item("Rechercher des mises à jour…", CheckUpdates));
        menu.Add(Item("Quitter Intelligent Cursor", Quit));
        menu.Opening += (_, _) => RefreshMenu();
        RefreshMenu();

        try
        {
            using var s = AssetLoader.Open(new Uri("avares://intelligent-cursor/Assets/AppIcon.png"));
            tray = new TrayIcon
            {
                Icon = new WindowIcon(new Bitmap(s)),
                ToolTipText = "Intelligent Cursor",
                Menu = menu,
                IsVisible = true,
            };
            tray.Clicked += (_, _) => ShowSettings();
            TrayIcon.SetIcons(this, [tray]);
        }
        catch (Exception e) { Log.Error("Icône de la zone de notification", e); }

        // Le menu n'est pas toujours prévenu de son ouverture : on le tient à jour.
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) => RefreshMenu();
        t.Start();
    }

    private static NativeMenuItem Item(string title, Action action)
    {
        var i = new NativeMenuItem(title);
        i.Click += (_, _) => Dispatcher.UIThread.Post(action);
        return i;
    }

    private static NativeMenuItem Check(string title, Action action)
    {
        var i = Item(title, action);
        i.ToggleType = NativeMenuItemToggleType.CheckBox;
        return i;
    }

    private void RefreshMenu()
    {
        discreetItem.IsChecked = Prefs.Discreet;
        privateItem.IsChecked = Prefs.PrivateMode;
        humanizeItem.IsChecked = Prefs.Humanize;
        agentItem.IsChecked = Prefs.AgentMode;
        agentAutoItem.IsChecked = !Prefs.AgentConfirm;
        int bg = BackgroundAgent.Shared.Count;
        backgroundItem.IsVisible = bg > 0;
        backgroundItem.Header = $"Arrêter {(bg > 1 ? $"les {bg} tâches" : "la tâche")} en arrière-plan";
        var keys = KeyConfig.Shared.Trigger.Label;
        statusLine.Header = hotkeys.IsRunning ? $"✓  Raccourci actif : {keys}" : "⚠  Raccourci inactif : ouvrir les réglages…";
        statusLine.IsEnabled = !hotkeys.IsRunning;
    }

    private async void AskTyped()
    {
        await Task.Delay(250);   // laisse le menu se fermer avant de capturer l'écran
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

    /// Exécute une commande clavier (Réglages › Raccourcis).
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
        InputController.Reset();
        hotkeys.Start();
    }

    private static void Bring(Window w)
    {
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        if (w.TryGetPlatformHandle()?.Handle is nint xid && xid != 0) X11.Activate(xid);
    }
}
