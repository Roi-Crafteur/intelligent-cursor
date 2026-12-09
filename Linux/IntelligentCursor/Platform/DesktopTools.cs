using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace IntelligentCursor;

/// Outils du mode Agent en plus de « computer use » : lancer une app, lister / changer de fenêtre,
/// exécuter une commande, taper touche par touche (VM, bureau à distance), presse-papiers.
internal static class DesktopTools
{
    public const string OpenApp = "open_app", ListWindows = "list_windows", FocusWindow = "focus_window",
        RunCommand = "run_command", TypeKeystrokes = "type_keystrokes", ReadClipboard = "read_clipboard",
        WriteClipboard = "write_clipboard";

    public static bool Handles(string name) => name is OpenApp or ListWindows or FocusWindow or RunCommand or TypeKeystrokes
        or ReadClipboard or WriteClipboard or PastConversations.ToolName;

    /// Définitions envoyées à Claude (outils « client », exécutés ici).
    public static JsonArray Definitions() =>
    [
        Tool(OpenApp,
            "Launch an application on this Linux computer by name, like searching it in the app launcher (e.g. \"Terminal\", \"Files\", \"Firefox\", \"Google Chrome\", \"Visual Studio Code\", \"Settings\", \"VirtualBox\", \"Text Editor\"). To go back to an app that is already open, use focus_window instead.",
            ("name", "string", "App name as shown in the app launcher, or an executable name.")),
        Tool(ListWindows,
            "List the open windows (app and title), including minimized ones and windows on other workspaces, and which one is active. Use it to find a window before focus_window. On Wayland desktops, only part of the windows may be listed.",
            []),
        Tool(FocusWindow,
            "Bring an open window to the front, restoring it if minimized and switching to its workspace if needed. Matches the window title or the app name, case-insensitively (e.g. \"Terminal\", \"debian [En fonction]\", \"Firefox\").",
            ("query", "string", "Part of the window title or the app name.")),
        Tool(RunCommand,
            "Run a command on THIS Linux computer (the host, not a VM or remote machine) with bash, wait for it, and return its output and exit code. Non-interactive: stdin is closed, so pass flags that avoid prompts, and never use sudo (it cannot ask for a password). Use it for quick local work (files, git, ping, ip, ssh with a command, VBoxManage, scripts). For commands the user should see, or that must run inside a VM / remote session, type them into that window instead.",
            ("command", "string", "The command line to run."),
            ("shell", "string", "\"bash\" (default) or \"sh\"."),
            ("timeout_seconds", "integer", "Maximum run time, 1-600 (use 60 unless it needs longer).")),
        Tool(TypeKeystrokes,
            "Type text by pressing the real keys one by one (with Shift/AltGr as needed). Use it for virtual machine consoles (VirtualBox, VMware, GNOME Boxes, virt-manager, QEMU), remote desktops (RDP, VNC) and other windows where the regular `type` action produces nothing or wrong characters. \\n presses Return and \\t presses Tab.",
            ("text", "string", "Text to type.")),
        Tool(ReadClipboard,
            "Return what is currently on the clipboard: text exactly as copied, the list of copied files, or a copied image. Use it after selecting and copying (ctrl+c, or ctrl+shift+c in a terminal) text you need to read precisely, such as long command output.",
            []),
        Tool(WriteClipboard,
            "Put text on the clipboard, replacing what was there, so it can be pasted at once (ctrl+v, or ctrl+shift+v in a terminal) instead of typed — e.g. a long script or configuration file.",
            ("text", "string", "Text to put on the clipboard.")),
    ];

    /// Contenu du presse-papiers pour Claude : texte, fichiers copiés ou image.
    public static JsonArray ClipboardContent()
    {
        var content = new JsonArray();
        try
        {
            if (XSelection.Read("CLIPBOARD", "text/uri-list") is { Length: > 0 } uris)
            {
                var files = Encoding.UTF8.GetString(uris).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(u => !u.StartsWith('#'))
                    .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var x) && x.IsFile ? x.LocalPath : u).ToList();
                if (files.Count > 0) content.Add(new JsonObject { ["type"] = "text", ["text"] = "Copied files:\n" + string.Join("\n", files) });
            }
            if (content.Count == 0 && ClipboardHelper.GetText() is string text)
                content.Add(new JsonObject { ["type"] = "text", ["text"] = text.Length == 0 ? "(empty text)" : Clip(text, 30000) });
            if (XSelection.Read("CLIPBOARD", "image/png") is { Length: > 0 and < 4_000_000 } png)
            {
                content.Add(new JsonObject { ["type"] = "text", ["text"] = "Copied image:" });
                content.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/png", ["data"] = Convert.ToBase64String(png) },
                });
            }
        }
        catch (Exception e) { Log.Error("Lecture du presse-papiers", e); }
        if (content.Count == 0) content.Add(new JsonObject { ["type"] = "text", ["text"] = "The clipboard is empty (or holds a format that can't be read)." });
        return content;
    }

    private static JsonObject Tool(string name, string description, params (string Name, string Type, string Description)[] props)
    {
        var properties = new JsonObject();
        foreach (var (n, t, d) in props) properties[n] = new JsonObject { ["type"] = t, ["description"] = d };
        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = new JsonArray(props.Select(p => (JsonNode)JsonValue.Create(p.Name)).ToArray()),
                ["additionalProperties"] = false,
            },
            ["strict"] = true,
            ["eager_input_streaming"] = true,
        };
    }

    // MARK: Lancer une app

    /// Noms courants → commandes possibles (la première installée l'emporte).
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["terminal"] = ["x-terminal-emulator", "kgx", "gnome-terminal", "ptyxis", "konsole", "xfce4-terminal", "mate-terminal", "lxterminal", "tilix", "alacritty", "kitty", "xterm"],
        ["console"] = ["x-terminal-emulator", "kgx", "gnome-terminal", "ptyxis", "konsole", "xfce4-terminal", "xterm"],
        ["fichiers"] = ["nautilus", "dolphin", "thunar", "nemo", "caja", "pcmanfm"],
        ["files"] = ["nautilus", "dolphin", "thunar", "nemo", "caja", "pcmanfm"],
        ["explorateur de fichiers"] = ["nautilus", "dolphin", "thunar", "nemo", "caja", "pcmanfm"],
        ["gestionnaire de fichiers"] = ["nautilus", "dolphin", "thunar", "nemo", "caja", "pcmanfm"],
        ["parametres"] = ["gnome-control-center", "systemsettings", "xfce4-settings-manager", "cinnamon-settings", "mate-control-center"],
        ["settings"] = ["gnome-control-center", "systemsettings", "xfce4-settings-manager", "cinnamon-settings", "mate-control-center"],
        ["reglages"] = ["gnome-control-center", "systemsettings", "xfce4-settings-manager"],
        ["editeur de texte"] = ["gnome-text-editor", "gedit", "kate", "kwrite", "mousepad", "xed", "pluma"],
        ["text editor"] = ["gnome-text-editor", "gedit", "kate", "kwrite", "mousepad", "xed", "pluma"],
        ["calculatrice"] = ["gnome-calculator", "kcalc", "galculator", "mate-calc"],
        ["calculator"] = ["gnome-calculator", "kcalc", "galculator", "mate-calc"],
        ["moniteur systeme"] = ["gnome-system-monitor", "plasma-systemmonitor", "ksysguard", "xfce4-taskmanager"],
        ["system monitor"] = ["gnome-system-monitor", "plasma-systemmonitor", "ksysguard", "xfce4-taskmanager"],
    };

    internal readonly record struct DesktopApp(string Id, string Name, string Path, string Exec, string Extra);

    private static List<DesktopApp>? apps;
    private static DateTime appsAt;

    /// Applications installées (fichiers .desktop), mises en cache 5 min.
    private static List<DesktopApp> Apps()
    {
        if (apps != null && (DateTime.Now - appsAt).TotalMinutes < 5) return apps;
        var dirs = new List<string>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        dirs.Add(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } dh ? dh : Path.Combine(home, ".local/share"));
        dirs.AddRange((Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } dd ? dd : "/usr/local/share:/usr/share").Split(':'));
        dirs.Add("/var/lib/flatpak/exports/share");
        dirs.Add(Path.Combine(home, ".local/share/flatpak/exports/share"));
        dirs.Add("/var/lib/snapd/desktop");
        var lang = (Environment.GetEnvironmentVariable("LANG") ?? "fr").Split('.')[0];
        var shortLang = lang.Split('_')[0];
        var seen = new HashSet<string>();
        var list = new List<DesktopApp>();
        foreach (var dir in dirs.Where(d => d.Length > 0).Select(d => Path.Combine(d, "applications")).Distinct())
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.desktop", SearchOption.AllDirectories); } catch { continue; }
            foreach (var file in files)
            {
                var id = Path.GetRelativePath(dir, file).Replace('/', '-');
                if (!seen.Add(id)) continue;   // le premier dossier l'emporte (comme XDG)
                try
                {
                    string? name = null, localName = null, exec = null, generic = null, keywords = null, type = null;
                    bool hidden = false, inEntry = false;
                    foreach (var raw in File.ReadLines(file))
                    {
                        var line = raw.Trim();
                        if (line.StartsWith('[')) { inEntry = line == "[Desktop Entry]"; continue; }
                        if (!inEntry) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        var key = line[..eq].Trim();
                        var val = line[(eq + 1)..].Trim();
                        switch (key)
                        {
                            case "Name": name = val; break;
                            case "Exec": exec = val; break;
                            case "Type": type = val; break;
                            case "NoDisplay" or "Hidden": hidden |= val == "true"; break;
                            case "GenericName": generic ??= val; break;
                            case "Keywords": keywords ??= val; break;
                        }
                        if (key == $"Name[{lang}]" || key == $"Name[{shortLang}]") localName = val;
                        if (key == $"GenericName[{lang}]" || key == $"GenericName[{shortLang}]") generic = val;
                        if (key == $"Keywords[{lang}]" || key == $"Keywords[{shortLang}]") keywords = val;
                    }
                    if (hidden || type != "Application" || exec == null || name == null) continue;
                    list.Add(new DesktopApp(id, localName ?? name, file, exec, $"{name} {generic} {keywords?.Replace(';', ' ')}"));
                }
                catch { }
            }
        }
        apps = list;
        appsAt = DateTime.Now;
        return list;
    }

    public static async Task<string> Launch(string name, CancellationToken ct)
    {
        var q = Normalize(name);
        if (q.Length == 0) throw new InvalidOperationException("Empty app name.");
        var before = X11.ActiveWindow();

        if (Aliases.TryGetValue(q, out var commands))
            foreach (var c in commands)
            {
                var exe = c.Split(' ')[0];
                if (!Tools.Has(exe)) continue;
                if (StartDetached(exe, c.Split(' ').Skip(1).ToArray()))
                {
                    await WaitForNewForeground(before, ct);
                    return $"Launched {name}.";
                }
            }

        var all = Apps();
        var match = BestMatch(all, q, a => a.Name) ?? BestMatch(all, q, a => Path.GetFileNameWithoutExtension(a.Id))
            ?? BestMatch(all, q, a => a.Extra);
        if (match is { } app && LaunchDesktop(app))
        {
            await WaitForNewForeground(before, ct);
            return $"Launched {app.Name}.";
        }
        // Nom d'exécutable (dans le PATH) : firefox, code, gimp…
        var bin = name.Trim();
        if (!bin.Contains('/') && !bin.Contains(' ') && Tools.Has(bin) && StartDetached(bin, []))
        {
            await WaitForNewForeground(before, ct);
            return $"Launched {name}.";
        }
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var close = all.Where(a => words.Any(w => w.Length > 2 && Normalize(a.Name + " " + a.Extra).Contains(w))).Select(a => a.Name).Distinct().Take(15).ToList();
        throw new InvalidOperationException($"No app named \"{name}\" was found." +
            (close.Count > 0 ? $" Similar apps: {string.Join(", ", close)}." : " Try another name, or open the app launcher (super) and search."));
    }

    /// Lance une application .desktop : gtk-launch / gio s'ils sont là (ils gèrent tout), sinon sa ligne Exec.
    private static bool LaunchDesktop(DesktopApp app)
    {
        if (Tools.Has("gio") && StartDetached("gio", ["launch", app.Path])) return true;
        if (Tools.Has("gtk-launch") && StartDetached("gtk-launch", [Path.GetFileNameWithoutExtension(app.Id)])) return true;
        if (Tools.Has("kioclient") && StartDetached("kioclient", ["exec", app.Path])) return true;
        // Ligne Exec sans ses codes (%f, %U…).
        var exec = System.Text.RegularExpressions.Regex.Replace(app.Exec, "%[fFuUdDnNickvm]", "").Replace("%%", "%").Trim();
        return StartDetached("sh", ["-c", exec]);
    }

    /// Démarre un programme détaché (il survit à l'app), dans le dossier personnel.
    private static bool StartDetached(string file, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(Tools.Has("setsid") ? "setsid" : file)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            if (Tools.Has("setsid")) psi.ArgumentList.Add(file);
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            p?.StandardInput.Close();
            return p != null;
        }
        catch (Exception e)
        {
            Log.Info($"Lancement de {file} impossible : {e.Message}");
            return false;
        }
    }

    /// Attend (au plus 4 s) qu'une nouvelle fenêtre passe au premier plan.
    private static async Task WaitForNewForeground(nint before, CancellationToken ct)
    {
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(200, ct);
            var fg = X11.ActiveWindow();
            if (fg != 0 && fg != before) { await Task.Delay(300, ct); return; }
        }
    }

    private static T? BestMatch<T>(IEnumerable<T> items, string q, Func<T, string> name) where T : struct
    {
        var list = items.Select(i => (Item: i, N: Normalize(name(i)))).ToList();
        foreach (var pick in new Func<string, bool>[]
        {
            n => n == q,
            n => n.StartsWith(q),
            n => n.Contains(q),
            n => q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(n.Contains),
        })
        {
            var found = list.Where(x => pick(x.N)).OrderBy(x => x.N.Length).ToList();
            if (found.Count > 0) return found[0].Item;
        }
        return null;
    }

    /// Minuscules, sans accents ni espaces superflus (« Paramètres » = « parametres »).
    public static string Normalize(string s)
    {
        var d = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return string.Join(' ', sb.ToString().Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    // MARK: Fenêtres (EWMH)

    internal readonly record struct Win(nint Handle, string Title, string App, bool Minimized, bool OtherDesktop, long Desktop);

    /// Fenêtres d'application (comme Alt+Tab), sauf celles d'Intelligent Cursor. Sous Wayland : celles d'XWayland seulement.
    public static List<Win> Windows() => X11.With(d =>
    {
        var root = X11.XDefaultRootWindow(d);
        var result = new List<Win>();
        long current = X11.WordsProperty(d, root, "_NET_CURRENT_DESKTOP") is { Length: > 0 } cd ? cd[0] : 0;
        nint hidden = X11.Atom(d, "_NET_WM_STATE_HIDDEN"), skip = X11.Atom(d, "_NET_WM_STATE_SKIP_TASKBAR");
        var badTypes = new[] { "_NET_WM_WINDOW_TYPE_DOCK", "_NET_WM_WINDOW_TYPE_DESKTOP", "_NET_WM_WINDOW_TYPE_SPLASH",
            "_NET_WM_WINDOW_TYPE_TOOLBAR", "_NET_WM_WINDOW_TYPE_MENU", "_NET_WM_WINDOW_TYPE_NOTIFICATION" }.Select(t => X11.Atom(d, t)).ToHashSet();
        foreach (var w in X11.WordsProperty(d, root, "_NET_CLIENT_LIST"))
        {
            try
            {
                if (X11.WordsProperty(d, w, "_NET_WM_WINDOW_TYPE").Any(badTypes.Contains)) continue;
                var state = X11.WordsProperty(d, w, "_NET_WM_STATE");
                if (state.Contains(skip)) continue;
                int pid = X11.WordsProperty(d, w, "_NET_WM_PID") is { Length: > 0 } p ? (int)p[0] : 0;
                if (pid == Environment.ProcessId) continue;
                var title = X11.StringProperty(d, w, "_NET_WM_NAME") ?? X11.StringProperty(d, w, "WM_NAME") ?? "";
                if (title.Length == 0) continue;
                string app = ActiveApp.NameOf(pid);
                if (app == "?") app = (X11.StringProperty(d, w, "WM_CLASS") ?? "?").Split('\0').LastOrDefault(s => s.Length > 0) ?? "?";
                long desk = X11.WordsProperty(d, w, "_NET_WM_DESKTOP") is { Length: > 0 } wd ? wd[0] : current;
                bool other = desk != current && desk != 0xFFFFFFFF && desk != -1;
                result.Add(new Win(w, title, app, state.Contains(hidden), other, desk));
            }
            catch { }
        }
        return result;
    }, new List<Win>());

    public static string DescribeWindows()
    {
        var fg = X11.ActiveWindow();
        var wins = Windows();
        if (wins.Count == 0)
            return Os.IsWayland
                ? "No window could be listed (on this Wayland desktop, native apps are not visible to list_windows). Use the screenshot, the dock/taskbar, or super (activities overview)."
                : "No open windows.";
        var sb = new StringBuilder();
        foreach (var w in wins.Take(50))
        {
            sb.Append($"- [{w.App}] {w.Title}");
            if (w.Handle == fg) sb.Append("  (active)");
            if (w.Minimized) sb.Append("  (minimized)");
            if (w.OtherDesktop) sb.Append("  (on another workspace)");
            sb.Append('\n');
        }
        if (Os.IsWayland) sb.Append("(Wayland: native Wayland apps may be missing from this list.)");
        return sb.ToString().TrimEnd();
    }

    public static async Task<string> Focus(string query, CancellationToken ct)
    {
        var q = Normalize(query);
        var wins = Windows();
        Win? pick = null;
        foreach (var test in new Func<Win, bool>[]
        {
            w => Normalize(w.Title) == q || Normalize(w.App) == q,
            w => Normalize(w.Title).Contains(q),
            w => Normalize(w.App).Contains(q),
            w => q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(Normalize(w.Title + " " + w.App).Contains),
        })
        {
            var found = wins.Where(test).OrderBy(w => w.OtherDesktop).ThenBy(w => w.Minimized).ToList();
            if (found.Count > 0) { pick = found[0]; break; }
        }
        if (pick is not Win win)
            throw new InvalidOperationException($"No open window matches \"{query}\". Open windows:\n{DescribeWindows()}");
        if (win.OtherDesktop)
            X11.With(d => X11.ClientMessage(d, X11.XDefaultRootWindow(d), "_NET_CURRENT_DESKTOP", win.Desktop, 0));
        X11.Activate(win.Handle);
        await Task.Delay(350, ct);
        var ok = X11.ActiveWindow() == win.Handle;
        return ok ? $"\"{win.Title}\" ({win.App}) is now in front."
            : $"Tried to bring \"{win.Title}\" ({win.App}) to the front; check the screenshot (if it's on another workspace, switch with super+Page_Up/Page_Down or ctrl+alt+Left/Right).";
    }

    // MARK: VM et bureau à distance

    private static readonly string[] RemoteApps =
    [
        "virtualboxvm", "virtualbox", "vmware", "vmware-vmx", "vmplayer", "qemu-system-x86_64", "qemu-system-aarch64",
        "qemu-system-i386", "remote-viewer", "virt-viewer", "virt-manager", "gnome-boxes", "vncviewer", "tigervnc",
        "xtigervncviewer", "remmina", "xfreerdp", "wlfreerdp", "sdl-freerdp", "krdc", "anydesk", "teamviewer", "rustdesk",
        "gnome-connections", "parsecd",
    ];

    /// L'app au premier plan est une machine virtuelle ou un bureau à distance : il faut taper de vraies touches.
    /// (Sous Linux, la frappe passe toujours par de vraies touches.)
    public static bool ForegroundIsRemote()
    {
        var n = ActiveApp.Current().Name;
        return RemoteApps.Any(r => n == r || n.StartsWith(r));
    }

    // MARK: Commandes

    /// Exécute une commande (bash ou sh) ; renvoie (sortie, erreurs, code) — code -1 si le délai est dépassé.
    public static async Task<(string Output, string Errors, int Code)> Run(string shell, string command, int timeoutSeconds, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(shell == "sh" ? "sh" : Tools.Has("bash") ? "bash" : "sh")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(command);
        psi.Environment["LC_ALL"] = Environment.GetEnvironmentVariable("LC_ALL") is { Length: > 0 } lc ? lc : "C.UTF-8";
        psi.Environment["DEBIAN_FRONTEND"] = "noninteractive";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["SUDO_ASKPASS"] = "/bin/false";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the shell.");
        p.StandardInput.Close();
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 600)));
        bool timedOut = false;
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            ct.ThrowIfCancellationRequested();
            timedOut = true;
        }
        string output = "", errors = "";
        try { output = await outTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        try { errors = await errTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        return (output, errors, timedOut ? -1 : p.ExitCode);
    }

    /// Résultat lisible pour Claude (tronqué au milieu si très long).
    public static string Format(string output, string errors, int code, int timeoutSeconds)
    {
        var sb = new StringBuilder();
        sb.Append(code == -1 ? $"Timed out after {timeoutSeconds} s (process killed)." : $"Exit code: {code}");
        if (output.Trim().Length > 0) sb.Append("\n\nOutput:\n").Append(Clip(output.TrimEnd()));
        if (errors.Trim().Length > 0) sb.Append("\n\nErrors:\n").Append(Clip(errors.TrimEnd(), 4000));
        if (output.Trim().Length == 0 && errors.Trim().Length == 0) sb.Append("\n(no output)");
        return sb.ToString();
    }

    private static string Clip(string s, int max = 12000)
    {
        if (s.Length <= max) return s;
        int head = max / 3, tail = max - head;
        return s[..head] + $"\n… [{s.Length - max} characters omitted] …\n" + s[^tail..];
    }
}
