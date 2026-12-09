using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace IntelligentCursor;

/// Outils du mode Agent en plus de « computer use » : lancer une app, lister / changer de fenêtre
/// (y compris sur un autre bureau virtuel), exécuter une commande, taper touche par touche (VM, bureau à distance).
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
            "Launch an application on this Windows PC by name, like typing it in the Start menu (e.g. \"Terminal\", \"PowerShell\", \"cmd\", \"VirtualBox\", \"VMware Workstation\", \"Google Chrome\", \"Visual Studio Code\", \"Explorateur de fichiers\", \"Paramètres\"). Opens a new window for apps that allow it. To go back to an app that is already open, use focus_window instead.",
            ("name", "string", "App name as shown in the Start menu, or an executable name.")),
        Tool(ListWindows,
            "List the open windows (app and title), including minimized ones and windows on other virtual desktops, and which one is active. Use it to find a window before focus_window.",
            []),
        Tool(FocusWindow,
            "Bring an open window to the front, restoring it if minimized and switching to its virtual desktop if needed. Matches the window title or the app name, case-insensitively (e.g. \"Ubuntu\", \"debian [En fonction]\", \"PowerShell\", \"Chrome\").",
            ("query", "string", "Part of the window title or the app name.")),
        Tool(RunCommand,
            "Run a command on THIS Windows PC (the host, not a VM or remote machine) in a hidden shell, wait for it, and return its output and exit code. Non-interactive: stdin is closed, so pass flags that avoid prompts. Use it for quick local work (files, git, ping, ipconfig, ssh with a command, VBoxManage, scripts). For commands the user should see, or that must run inside a VM / remote session, type them into that window instead.",
            ("command", "string", "The command line to run."),
            ("shell", "string", "\"powershell\" (default) or \"cmd\"."),
            ("timeout_seconds", "integer", "Maximum run time, 1-600 (use 60 unless it needs longer).")),
        Tool(TypeKeystrokes,
            "Type text by pressing the real keys one by one (with Shift/AltGr as needed) instead of inserting characters. Use it for virtual machine consoles (VirtualBox, VMware, Hyper-V, QEMU), remote desktops (RDP, VNC) and other windows where the regular `type` action produces nothing or wrong characters. \\n presses Return and \\t presses Tab.",
            ("text", "string", "Text to type.")),
        Tool(ReadClipboard,
            "Return what is currently on the clipboard: text exactly as copied, the list of copied files, or a copied image. Use it after selecting and copying (ctrl+c) text you need to read precisely, such as long command output.",
            []),
        Tool(WriteClipboard,
            "Put text on the clipboard, replacing what was there, so it can be pasted at once (ctrl+v) instead of typed — e.g. a long script or configuration file.",
            ("text", "string", "Text to put on the clipboard.")),
    ];

    /// Contenu du presse-papiers pour Claude : texte, fichiers copiés ou image (thread de l'interface).
    public static JsonArray ClipboardContent()
    {
        var content = new JsonArray();
        try
        {
            if (System.Windows.Clipboard.ContainsFileDropList())
            {
                var files = System.Windows.Clipboard.GetFileDropList().Cast<string>().ToList();
                content.Add(new JsonObject { ["type"] = "text", ["text"] = "Copied files:\n" + string.Join("\n", files) });
            }
            if (ClipboardHelper.GetText() is string text)
                content.Add(new JsonObject { ["type"] = "text", ["text"] = text.Length == 0 ? "(empty text)" : Clip(text, 30000) });
            if (System.Windows.Clipboard.ContainsImage() && System.Windows.Clipboard.GetImage() is System.Windows.Media.Imaging.BitmapSource img)
            {
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
                using var ms = new MemoryStream();
                enc.Save(ms);
                if (ms.Length < 4_000_000)
                {
                    content.Add(new JsonObject { ["type"] = "text", ["text"] = "Copied image:" });
                    content.Add(new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/png", ["data"] = Convert.ToBase64String(ms.ToArray()) },
                    });
                }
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

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["terminal"] = "wt.exe", ["windows terminal"] = "wt.exe", ["wt"] = "wt.exe",
        ["powershell"] = "powershell.exe", ["windows powershell"] = "powershell.exe", ["pwsh"] = "pwsh.exe",
        ["cmd"] = "cmd.exe", ["invite de commandes"] = "cmd.exe", ["command prompt"] = "cmd.exe", ["console"] = "cmd.exe",
        ["explorer"] = "explorer.exe", ["explorateur"] = "explorer.exe", ["explorateur de fichiers"] = "explorer.exe", ["file explorer"] = "explorer.exe",
        ["notepad"] = "notepad.exe", ["bloc-notes"] = "notepad.exe", ["bloc notes"] = "notepad.exe",
        ["calculatrice"] = "calc.exe", ["calculator"] = "calc.exe", ["paint"] = "mspaint.exe",
        ["gestionnaire des taches"] = "taskmgr.exe", ["task manager"] = "taskmgr.exe",
        ["parametres"] = "ms-settings:", ["settings"] = "ms-settings:", ["reglages"] = "ms-settings:",
        ["panneau de configuration"] = "control.exe", ["control panel"] = "control.exe",
        ["bureau a distance"] = "mstsc.exe", ["remote desktop"] = "mstsc.exe", ["connexion bureau a distance"] = "mstsc.exe",
        ["regedit"] = "regedit.exe", ["editeur du registre"] = "regedit.exe",
    };

    private static List<(string Name, string Id)>? startApps;
    private static DateTime startAppsAt;

    /// Applications du menu Démarrer (bureau et Store), via Get-StartApps (mis en cache 5 min).
    private static async Task<List<(string Name, string Id)>> StartApps(CancellationToken ct)
    {
        if (startApps != null && (DateTime.Now - startAppsAt).TotalMinutes < 5) return startApps;
        var (output, _, code) = await Run("powershell",
            "Get-StartApps | Select-Object Name, AppID | ConvertTo-Json -Compress", 20, ct);
        var list = new List<(string, string)>();
        if (code == 0)
        {
            try
            {
                var node = JsonNode.Parse(output.Trim());
                var items = node as JsonArray ?? new JsonArray(node?.DeepClone());
                foreach (var it in items)
                {
                    var n = ClaudeClient.Str(it?["Name"]);
                    var id = ClaudeClient.Str(it?["AppID"]);
                    if (!string.IsNullOrEmpty(n) && !string.IsNullOrEmpty(id)) list.Add((n, id));
                }
            }
            catch (Exception e) { Log.Error("Get-StartApps", e); }
        }
        startApps = list;
        startAppsAt = DateTime.Now;
        return list;
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int dwProcessId);

    public static async Task<string> Launch(string name, CancellationToken ct)
    {
        var q = Normalize(name);
        if (q.Length == 0) throw new InvalidOperationException("Empty app name.");
        AllowSetForegroundWindow(-1);
        var before = Native.GetForegroundWindow();

        if (Aliases.TryGetValue(q, out var target))
        {
            if (TryStart(target) || (target == "wt.exe" && TryStart("powershell.exe")))
            {
                await WaitForNewForeground(before, ct);
                return $"Launched {name}.";
            }
        }

        var apps = await StartApps(ct);
        var match = BestMatch(apps, q, a => a.Name);
        if (match is { } app)
        {
            if (TryStart("explorer.exe", $"shell:AppsFolder\\{app.Id}"))
            {
                await WaitForNewForeground(before, ct);
                return $"Launched {app.Name}.";
            }
        }
        // Nom d'exécutable (App Paths, PATH) : chrome, code, notepad++…
        if (TryStart(name.Trim()))
        {
            await WaitForNewForeground(before, ct);
            return $"Launched {name}.";
        }
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var close = apps.Where(a => words.Any(w => w.Length > 2 && Normalize(a.Name).Contains(w))).Select(a => a.Name).Distinct().Take(15).ToList();
        throw new InvalidOperationException($"No app named \"{name}\" was found." +
            (close.Count > 0 ? $" Similar apps: {string.Join(", ", close)}." : " Try another name, or open the Start menu (super) and search."));
    }

    private static bool TryStart(string file, string? args = null)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
            if (args != null) psi.Arguments = args;
            using var p = Process.Start(psi);
            return true;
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
            var fg = Native.GetForegroundWindow();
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

    // MARK: Fenêtres

    internal readonly record struct Win(nint Handle, string Title, string App, bool Minimized, bool OtherDesktop);

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hWnd, uint uCmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(nint hWnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);

    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint topLevelWindow, out int onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(nint topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(nint topLevelWindow, ref Guid desktopId);
    }

    [ComImport, Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")]
    private class VirtualDesktopManager { }

    private static IVirtualDesktopManager? desktops;

    private static bool? OnCurrentDesktop(nint hwnd)
    {
        try
        {
            desktops ??= (IVirtualDesktopManager)new VirtualDesktopManager();
            return desktops.IsWindowOnCurrentVirtualDesktop(hwnd, out var on) == 0 ? on != 0 : null;
        }
        catch { return null; }
    }

    private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, DWMWA_CLOAKED = 14, SW_RESTORE = 9;
    private const uint GW_OWNER = 4;

    /// Fenêtres « d'application » visibles (comme Alt+Tab), sauf celles d'Intelligent Cursor.
    public static List<Win> Windows()
    {
        var own = (uint)Environment.ProcessId;
        var result = new List<Win>();
        var names = new Dictionary<uint, string>();
        EnumWindows((h, _) =>
        {
            try
            {
                if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != 0) return true;
                if ((Native.GetWindowLongPtr(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
                int len = GetWindowTextLength(h);
                if (len == 0) return true;
                Native.GetWindowThreadProcessId(h, out var pid);
                if (pid == own) return true;
                bool other = false;
                if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, 4) == 0 && cloaked != 0)
                {
                    // Masquée : sur un autre bureau virtuel (on la garde), ou suspendue / cachée (on l'ignore).
                    if (OnCurrentDesktop(h) != false) return true;
                    other = true;
                }
                var sb = new StringBuilder(len + 1);
                GetWindowText(h, sb, sb.Capacity);
                if (!names.TryGetValue(pid, out var app))
                {
                    try { using var p = Process.GetProcessById((int)pid); app = p.ProcessName; } catch { app = "?"; }
                    names[pid] = app;
                }
                result.Add(new Win(h, sb.ToString(), app, IsIconic(h), other));
            }
            catch { }
            return true;
        }, 0);
        return result;
    }

    public static string DescribeWindows()
    {
        var fg = Native.GetForegroundWindow();
        var wins = Windows();
        if (wins.Count == 0) return "No open windows.";
        var sb = new StringBuilder();
        foreach (var w in wins.Take(50))
        {
            sb.Append($"- [{w.App}] {w.Title}");
            if (w.Handle == fg) sb.Append("  (active)");
            if (w.Minimized) sb.Append("  (minimized)");
            if (w.OtherDesktop) sb.Append("  (on another virtual desktop)");
            sb.Append('\n');
        }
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
        if (win.Minimized) ShowWindow(win.Handle, SW_RESTORE);
        Native.ForceForeground(win.Handle);
        await Task.Delay(350, ct);
        var ok = Native.GetForegroundWindow() == win.Handle;
        return ok ? $"\"{win.Title}\" ({win.App}) is now in front."
            : $"Tried to bring \"{win.Title}\" ({win.App}) to the front; check the screenshot (if it's on another virtual desktop, switch with ctrl+super+Left/Right).";
    }

    // MARK: VM et bureau à distance

    private static readonly string[] RemoteApps =
    [
        "virtualboxvm", "virtualbox", "vmware", "vmware-vmx", "vmplayer", "vmconnect", "mstsc", "msrdc",
        "qemu-system-x86_64", "qemu-system-aarch64", "qemu-system-i386", "remote-viewer", "vncviewer", "tvnviewer",
        "anydesk", "teamviewer", "parsecd", "rustdesk", "windowsapp",
    ];

    /// L'app au premier plan est une machine virtuelle ou un bureau à distance : il faut taper de vraies touches.
    public static bool ForegroundIsRemote()
    {
        try
        {
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out var pid);
            using var p = Process.GetProcessById((int)pid);
            var n = p.ProcessName.ToLowerInvariant();
            return RemoteApps.Any(r => n == r || n.StartsWith(r));
        }
        catch { return false; }
    }

    // MARK: Commandes

    /// Exécute une commande sans fenêtre ; renvoie (sortie, erreurs, code) — code -1 si le délai est dépassé.
    public static async Task<(string Output, string Errors, int Code)> Run(string shell, string command, int timeoutSeconds, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (shell == "cmd")
        {
            psi.FileName = "cmd.exe";
            psi.Arguments = $"/d /s /c \"chcp 65001>nul & {command}\"";
        }
        else
        {
            psi.FileName = "powershell.exe";
            var script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; " + command;
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-EncodedCommand");
            psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        }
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
