using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace IntelligentCursor;

/// Mises à jour automatiques depuis les Releases d'un dépôt GitHub (Réglages › Général › Mises à jour).
/// La release doit contenir l'exécutable Linux (IntelligentCursor-Linux-x64, publié par scripts/release.sh).
///
/// Sécurité : téléchargement uniquement en HTTPS depuis GitHub, depuis le dépôt indiqué ; l'exécutable doit être
/// une app « Intelligent Cursor » dont la version correspond à la release, sinon il est refusé.
internal sealed class Updater
{
    public static readonly Updater Shared = new();
    public event Action? Changed;

    public string Status { get; private set; } = "";
    public bool Busy { get; private set; }

    private string? readyExe;          // nouvelle version téléchargée et vérifiée
    private string readyVersion = "";
    private DispatcherTimer? timer;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static string CurrentVersion
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version;
            return v == null ? "0" : v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
        }
    }

    private void SetStatus(string s)
    {
        Status = s;
        Changed?.Invoke();
    }

    /// Vérification au lancement (après 20 s), puis toutes les 6 h.
    public async void Start()
    {
        timer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        timer.Tick += async (_, _) => await Check(false);
        timer.Start();
        await Task.Delay(20_000);
        await Check(false);
    }

    public async Task Check(bool userInitiated)
    {
        if (Busy) return;
        if (!userInitiated && !Prefs.AutoUpdate) return;
        var repo = Prefs.UpdateRepo;
        if (repo.Split('/').Length != 2)
        {
            if (userInitiated) SetStatus("Indique d'abord le dépôt GitHub (propriétaire/nom).");
            return;
        }
        if (readyExe != null && File.Exists(readyExe))
        {
            PromptInstall();
            return;
        }
        Busy = true;
        SetStatus("Recherche de mises à jour…");
        try
        {
            var (version, url) = await LatestRelease(repo);
            if (!IsNewer(version, CurrentVersion))
            {
                SetStatus($"Intelligent Cursor est à jour ({CurrentVersion}).");
                return;
            }
            SetStatus($"Téléchargement de la version {version}…");
            var exe = await Download(url, version);
            await Verify(exe, version);
            readyExe = exe;
            readyVersion = version;
            SetStatus($"Version {version} prête à installer.");
            PromptInstall();
        }
        catch (Exception e)
        {
            Log.Error("Mise à jour", e);
            SetStatus($"Mise à jour impossible : {e.Message}");
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    public void InstallOnQuitIfReady()
    {
        if (readyExe == null || !File.Exists(readyExe)) return;
        try { Swap(readyExe, relaunch: false); } catch (Exception e) { Log.Error("Installation à la fermeture", e); }
    }

    /// Nom de l'exécutable Linux dans les releases.
    public const string AssetName = "IntelligentCursor-Linux-x64";

    private static async Task<(string Version, Uri Url)> LatestRelease(string repo)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        req.Headers.TryAddWithoutValidation("User-Agent", "IntelligentCursor-Updater");
        using var resp = await Http.SendAsync(req);
        int code = (int)resp.StatusCode;
        if (code != 200) throw new InvalidOperationException(code == 404 ? $"aucune release publiée sur {repo}." : $"GitHub a répondu {code}.");
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
        var tag = ClaudeClient.Str(json?["tag_name"]) ?? throw new InvalidOperationException("release sans version.");
        var assets = json?["assets"] as JsonArray ?? new JsonArray();
        var exe = assets.OfType<JsonObject>()
            .Select(a => (Name: ClaudeClient.Str(a["name"]) ?? "", Url: ClaudeClient.Str(a["browser_download_url"]) ?? ""))
            .FirstOrDefault(a => a.Name == AssetName);
        if (exe.Url == null || exe.Url.Length == 0 || !Uri.TryCreate(exe.Url, UriKind.Absolute, out var url) || url.Scheme != "https")
            throw new InvalidOperationException("la dernière release ne contient pas encore de version Linux.");
        return (tag.StartsWith('v') ? tag[1..] : tag, url);
    }

    private static async Task<string> Download(Uri url, string version)
    {
        var dir = Path.Combine(Log.Dir, "Update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"intelligent-cursor-{version}");
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "IntelligentCursor-Updater");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("téléchargement refusé.");
        var host = resp.RequestMessage?.RequestUri?.Host ?? "";
        if (!host.EndsWith("github.com") && !host.EndsWith("githubusercontent.com"))
            throw new InvalidOperationException($"téléchargement redirigé vers {host} : refusé.");
        await using (var fs = File.Create(path))
            await resp.Content.CopyToAsync(fs);
        return path;
    }

    /// L'exécutable doit être une app Intelligent Cursor de la version annoncée : on le lance avec
    /// --print-version, il écrit son identité dans un fichier puis s'arrête aussitôt.
    private static async Task Verify(string exe, string version)
    {
        var bytes = new byte[4];
        using (var f = File.OpenRead(exe))
        {
            if (f.Length < 1_000_000 || f.Read(bytes, 0, 4) != 4 || bytes[0] != 0x7F || bytes[1] != 'E' || bytes[2] != 'L' || bytes[3] != 'F')
                throw new InvalidOperationException("le fichier téléchargé n'est pas un exécutable valide.");
        }
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        var outFile = Path.Combine(Path.GetTempPath(), $"ic-version-{Guid.NewGuid():N}.txt");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--print-version", outFile }, UseShellExecute = false })
                ?? throw new InvalidOperationException("impossible de lancer la nouvelle version.");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(); } catch { } throw new InvalidOperationException("la nouvelle version ne répond pas."); }
            var id = File.Exists(outFile) ? (await File.ReadAllTextAsync(outFile)).Trim() : "";
            if (!id.StartsWith(Program.VersionTag + " "))
                throw new InvalidOperationException("l'exécutable téléchargé n'est pas Intelligent Cursor : refusé par sécurité.");
            var v = id[(Program.VersionTag.Length + 1)..];
            if (Updater.IsNewer(version, v) || Updater.IsNewer(v, version))
                throw new InvalidOperationException($"version de l'exécutable ({v}) différente de la release ({version}).");
        }
        finally
        {
            try { File.Delete(outFile); } catch { }
        }
    }

    private Window? prompt;

    private void PromptInstall()
    {
        if (readyExe == null || prompt != null) return;
        var text = new TextBlock
        {
            Text = $"La version {readyVersion} est téléchargée et vérifiée. Installer maintenant redémarre l'app (quelques secondes). Sinon, elle s'installera quand tu quitteras l'app.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        var later = new Button { Content = "Plus tard" };
        var now = new Button { Content = "Installer et redémarrer", Classes = { "accent" } };
        var w = new Window
        {
            Title = $"Intelligent Cursor {readyVersion} est disponible",
            Width = 440, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20), Spacing = 16,
                Children =
                {
                    text,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { later, now } },
                },
            },
        };
        Form.StyleWindow(w);
        later.Click += (_, _) => w.Close();
        now.Click += (_, _) =>
        {
            w.Close();
            if (readyExe == null) return;
            try
            {
                Swap(readyExe, relaunch: true);
                readyExe = null;
                LinuxApp.Quit();
            }
            catch (Exception e) { SetStatus($"Installation impossible : {e.Message}"); }
        };
        w.Closed += (_, _) => prompt = null;
        prompt = w;
        w.Show();
    }

    /// Un petit script attend la fin de l'app, remplace l'exécutable, puis relance (si demandé).
    private static void Swap(string newExe, bool relaunch)
    {
        var current = Environment.ProcessPath ?? throw new InvalidOperationException("emplacement de l'app inconnu.");
        var dir = Path.GetDirectoryName(current) ?? "/";
        if (Libc.Access(dir, Libc.W_OK) != 0)
            throw new InvalidOperationException($"le dossier {dir} n'est pas modifiable : réinstalle avec install.sh.");
        var script = Path.Combine(Path.GetTempPath(), $"intelligent-cursor-update-{Guid.NewGuid():N}.sh");
        var pid = Environment.ProcessId;
        static string Q(string s) => "'" + s.Replace("'", "'\\''") + "'";
        var lines = new[]
        {
            "#!/bin/sh",
            $"while kill -0 {pid} 2>/dev/null; do sleep 0.5; done",
            $"cp -f {Q(newExe)} {Q(current)}.new && chmod 755 {Q(current)}.new && mv -f {Q(current)}.new {Q(current)}",
            $"rm -f {Q(newExe)}",
            relaunch ? $"setsid {Q(current)} >/dev/null 2>&1 < /dev/null &" : "",
            "rm -f \"$0\"",
        };
        File.WriteAllText(script, string.Join("\n", lines) + "\n", new System.Text.UTF8Encoding(false));
        var psi = new ProcessStartInfo("setsid") { UseShellExecute = false };
        psi.ArgumentList.Add("sh");
        psi.ArgumentList.Add(script);
        Process.Start(psi);
        Log.Info($"Mise à jour : remplacement programmé ({(relaunch ? "avec" : "sans")} relance)");
    }

    public static bool IsNewer(string a, string b)
    {
        static int[] Parts(string v) => v.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var x = Parts(a);
        var y = Parts(b);
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int l = i < x.Length ? x[i] : 0, r = i < y.Length ? y[i] : 0;
            if (l != r) return l > r;
        }
        return false;
    }
}
