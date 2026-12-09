using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;

namespace IntelligentCursor;

/// Mises à jour automatiques depuis les Releases d'un dépôt GitHub (Réglages › Général › Mises à jour).
/// La release doit contenir l'exécutable Windows (IntelligentCursor-Windows.exe, publié par scripts/release.sh).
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
            .Where(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.Name.Contains("windows", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        if (exe.Url.Length == 0 || !Uri.TryCreate(exe.Url, UriKind.Absolute, out var url) || url.Scheme != "https")
            throw new InvalidOperationException("la dernière release ne contient pas d'exécutable Windows (.exe).");
        return (tag.StartsWith('v') ? tag[1..] : tag, url);
    }

    private static async Task<string> Download(Uri url, string version)
    {
        var dir = Path.Combine(Log.Dir, "Update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"IntelligentCursor-{version}.exe");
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
        var bytes = new byte[2];
        using (var f = File.OpenRead(exe))
        {
            if (f.Length < 1_000_000 || f.Read(bytes, 0, 2) != 2 || bytes[0] != 'M' || bytes[1] != 'Z')
                throw new InvalidOperationException("le fichier téléchargé n'est pas un exécutable valide.");
        }
        var outFile = Path.Combine(Path.GetTempPath(), $"ic-version-{Guid.NewGuid():N}.txt");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--print-version", outFile }, UseShellExecute = false, CreateNoWindow = true })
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

    private void PromptInstall()
    {
        if (readyExe == null) return;
        var r = MessageBox.Show(
            $"La version {readyVersion} est téléchargée et vérifiée. Installer maintenant redémarre l'app (quelques secondes). Sinon, elle s'installera quand tu quitteras l'app.\n\nInstaller et redémarrer maintenant ?",
            $"Intelligent Cursor {readyVersion} est disponible", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (r != MessageBoxResult.Yes) return;
        try
        {
            Swap(readyExe, relaunch: true);
            readyExe = null;
            Application.Current.Shutdown();
        }
        catch (Exception e)
        {
            SetStatus($"Installation impossible : {e.Message}");
        }
    }

    /// Un petit script attend la fin de l'app, remplace l'exécutable, puis relance (si demandé).
    private static void Swap(string newExe, bool relaunch)
    {
        var current = Environment.ProcessPath ?? throw new InvalidOperationException("emplacement de l'app inconnu.");
        var script = Path.Combine(Path.GetTempPath(), $"IntelligentCursor-update-{Guid.NewGuid():N}.cmd");
        var pid = Environment.ProcessId;
        var lines = new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            ":wait",
            $"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul && (timeout /t 1 /nobreak >nul & goto wait)",
            "set tries=0",
            ":copy",
            $"copy /Y \"{newExe}\" \"{current}\" >nul",
            "if errorlevel 1 (set /a tries+=1 & timeout /t 1 /nobreak >nul & if %tries% lss 10 goto copy)",
            $"del \"{newExe}\" >nul 2>&1",
            relaunch ? $"start \"\" \"{current}\"" : "",
            "del \"%~f0\"",
        };
        File.WriteAllLines(script, lines, new System.Text.UTF8Encoding(false));
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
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
