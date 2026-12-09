using System.Diagnostics;
using Whisper.net;

namespace IntelligentCursor;

/// Modèles de reconnaissance vocale (Whisper, exécuté sur l'ordinateur), téléchargés à la demande depuis
/// Hugging Face dans ~/.local/share/IntelligentCursor/models.
internal static class SpeechModel
{
    public static readonly string[] Sizes = ["tiny", "base", "small", "medium"];

    public static string Label(string size) => size switch
    {
        "tiny" => "Très léger (75 Mo, rapide, moins précis)",
        "base" => "Léger (140 Mo, recommandé)",
        "small" => "Moyen (470 Mo, plus précis)",
        "medium" => "Grand (1,5 Go, le plus précis, lent)",
        _ => size,
    };

    private const string PrefKeyName = "speechModel";

    public static string Current
    {
        get => Prefs.GetString(PrefKeyName) is { Length: > 0 } s && Sizes.Contains(s) ? s : "base";
        set => Prefs.Set(PrefKeyName, Sizes.Contains(value) ? value : "base");
    }

    public static string Dir => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"),
        "IntelligentCursor", "models");

    public static string PathOf(string size) => Path.Combine(Dir, $"ggml-{size}.bin");

    public static bool IsInstalled(string size) => File.Exists(PathOf(size));

    /// Le modèle choisi s'il est installé, sinon le plus gros des modèles installés.
    public static string? Usable() =>
        IsInstalled(Current) ? PathOf(Current) : Sizes.Reverse().Where(IsInstalled).Select(PathOf).FirstOrDefault();

    public static async Task DownloadAsync(string size, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Dir);
        var url = $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-{size}.bin";
        var part = PathOf(size) + ".part";
        Log.Info($"Téléchargement du modèle vocal {size}");
        using var http = new HttpClient { Timeout = TimeSpan.FromHours(2) };
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(part))
        {
            var buf = new byte[1 << 16];
            long done = 0;
            int n;
            var lastReport = 0L;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0 && Environment.TickCount64 - lastReport > 100)
                {
                    lastReport = Environment.TickCount64;
                    progress.Report((double)done / total);
                }
            }
            if (total > 0 && done != total) throw new IOException("Téléchargement incomplet.");
        }
        File.Move(part, PathOf(size), overwrite: true);
        progress.Report(1);
        Log.Info($"Modèle vocal {size} installé");
    }
}

/// Dictée en direct : micro (parecord / pw-record / arecord) → Whisper, sur l'ordinateur.
/// Le texte provisoire est recalculé pendant que tu parles ; la transcription finale à l'arrêt.
/// Les callbacks sont renvoyés sur le thread de l'interface.
internal sealed class SpeechRecognizer
{
    public Action<string> OnPartial = _ => { };
    public Action<double> OnLevel = _ => { };

    private Process? recorder;
    private readonly List<float> samples = new();
    private readonly object gate = new();
    private readonly SemaphoreSlim busy = new(1, 1);
    private volatile bool running;
    private int generation;
    private string latest = "";
    private double peak;

    private static WhisperFactory? factory;
    private static string? factoryPath;
    private static readonly object FactoryGate = new();

    private const int Rate = 16000;

    public static bool MicrophoneAllowed => true;
    public static bool OnlineSpeechAllowed => true;
    public static bool LanguageInstalled(string tag) => true;

    private static void Post(Action a) => Avalonia.Threading.Dispatcher.UIThread.Post(a);

    private static WhisperFactory Factory()
    {
        var path = SpeechModel.Usable() ?? throw new InvalidOperationException(
            "Télécharge d'abord le modèle de reconnaissance vocale : Réglages › Autorisations › Reconnaissance vocale. En attendant, écris ta question dans la barre.");
        lock (FactoryGate)
        {
            if (factory != null && factoryPath == path) return factory;
            factory?.Dispose();
            factory = WhisperFactory.FromPath(path);
            factoryPath = path;
            Log.Info($"Reconnaissance vocale prête ({Path.GetFileName(path)})");
            return factory;
        }
    }

    private static string Lang(string language) => language.Split('-', '_')[0].ToLowerInvariant() is { Length: 2 } l ? l : "auto";

    /// Charge le modèle à l'avance, pour que la première dictée ne prenne pas de retard.
    public void Warm(string language)
    {
        if (SpeechModel.Usable() == null) return;
        Task.Run(() => { try { Factory(); } catch (Exception e) { Log.Info($"Reconnaissance vocale : {e.Message}"); } });
    }

    public Task StartAsync(string language)
    {
        Cancel();
        int gen = ++generation;
        lock (gate) samples.Clear();
        latest = "";
        peak = 0;
        Factory();   // erreur claire si le modèle manque
        var (tool, args) = RecorderCommand() ?? throw new InvalidOperationException(
            "Aucun outil d'enregistrement du micro n'est installé (parecord, pw-record ou arecord). Installe « pulseaudio-utils » ou « pipewire-bin », ou « alsa-utils ».");
        var psi = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi) ?? throw new InvalidOperationException(); }
        catch (Exception e) { throw new InvalidOperationException($"Micro indisponible ({tool} : {e.Message})."); }
        recorder = p;
        running = true;
        var stream = p.StandardOutput.BaseStream;
        _ = Task.Run(() => ReadAudio(stream, gen));
        _ = Task.Run(() => PartialLoop(language, gen));
        _ = Task.Run(async () =>
        {
            // Outil qui s'arrête aussitôt : micro absent ou refusé.
            await Task.Delay(800);
            if (gen == generation && p.HasExited && running)
            {
                var err = "";
                try { err = p.StandardError.ReadToEnd().Trim(); } catch { }
                Log.Error($"Enregistrement du micro arrêté ({tool}) : {err}");
            }
        });
        Log.Debug($"Micro : {tool}");
        return Task.CompletedTask;
    }

    /// Outil d'enregistrement disponible et ses arguments (16 kHz, mono, 16 bits, sur la sortie standard).
    public static (string Tool, string[] Args)? RecorderCommand()
    {
        if (Tools.Has("parecord")) return ("parecord", ["--raw", "--rate=16000", "--channels=1", "--format=s16le", "--latency-msec=50"]);
        if (Tools.Has("pw-record")) return ("pw-record", ["--rate", "16000", "--channels", "1", "--format", "s16", "-"]);
        if (Tools.Has("arecord")) return ("arecord", ["-q", "-f", "S16_LE", "-r", "16000", "-c", "1", "-t", "raw"]);
        return null;
    }

    private void ReadAudio(Stream s, int gen)
    {
        var buf = new byte[3200];   // 100 ms
        int carry = -1;
        try
        {
            while (true)
            {
                int n = s.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                double sum = 0;
                int count = 0;
                lock (gate)
                {
                    int i = 0;
                    if (carry >= 0 && n > 0) { samples.Add((short)(carry | (buf[0] << 8)) / 32768f); carry = -1; i = 1; }
                    for (; i + 1 < n; i += 2)
                    {
                        float v = (short)(buf[i] | (buf[i + 1] << 8)) / 32768f;
                        samples.Add(v);
                        sum += v * v;
                        count++;
                    }
                    if (i < n) carry = buf[i];
                }
                if (count == 0) continue;
                double rms = Math.Sqrt(sum / count);
                peak = Math.Max(peak, rms);
                double db = 20 * Math.Log10(Math.Max(rms, 0.00001));
                double level = Math.Clamp((db + 50) / 40, 0, 1);
                Post(() => { if (running && gen == generation) OnLevel(level); });
            }
        }
        catch { }
    }

    private float[] Snapshot() { lock (gate) return samples.ToArray(); }

    /// Texte provisoire : la transcription est relancée sur tout l'audio dès que la précédente est finie.
    private async Task PartialLoop(string language, int gen)
    {
        await Task.Delay(1200);
        while (running && gen == generation)
        {
            var audio = Snapshot();
            if (audio.Length > Rate / 2 && peak > 0.01)
            {
                var text = await Transcribe(audio, language, CancellationToken.None);
                if (running && gen == generation && text != null)
                {
                    latest = text;
                    Post(() => { if (gen == generation) OnPartial(text); });
                }
            }
            await Task.Delay(400);
        }
    }

    private async Task<string?> Transcribe(float[] audio, string language, CancellationToken ct)
    {
        await busy.WaitAsync(ct);
        try
        {
            var lang = Lang(language);
            var b = Factory().CreateBuilder().WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8)).WithNoContext();
            b = lang == "auto" ? b.WithLanguageDetection() : b.WithLanguage(lang);
            await using var proc = b.Build();
            var parts = new List<string>();
            await foreach (var seg in proc.ProcessAsync(audio, ct)) parts.Add(seg.Text);
            return Clean(string.Join(" ", parts));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error("Reconnaissance vocale", e);
            return null;
        }
        finally { busy.Release(); }
    }

    /// Retire ce que Whisper invente sur du silence ou de la musique ([Musique], « Sous-titres réalisés par… »).
    private static string Clean(string t)
    {
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\[[^\]]*\]|\([^)]*(musique|music|rires|applaudissements)[^)]*\)|\*[^*]*\*", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (var junk in new[] { "Sous-titres réalisés par la communauté d'Amara.org", "Sous-titrage ST' 501", "Merci d'avoir regardé",
                     "Thank you for watching", "Sous-titrage Société Radio-Canada" })
            t = t.Replace(junk, "", StringComparison.OrdinalIgnoreCase);
        return string.Join(' ', t.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private void StopRecorder()
    {
        var p = recorder;
        recorder = null;
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(); } catch { }
        try { p.Dispose(); } catch { }
    }

    /// Arrête l'écoute et renvoie la transcription finale (sur tout l'audio).
    public async Task<string> StopAsync()
    {
        if (!running) return latest.Trim();
        running = false;
        int gen = ++generation;
        await Task.Delay(120);   // derniers échantillons
        StopRecorder();
        var audio = Snapshot();
        if (audio.Length < Rate / 4 || peak < 0.008) return "";   // silence
        // Whisper attend au moins une seconde d'audio : on complète par du silence.
        if (audio.Length < Rate + Rate / 10) Array.Resize(ref audio, Rate + Rate / 10);
        var text = await Transcribe(audio, Prefs.Language, CancellationToken.None);
        if (gen != generation) return "";
        latest = text ?? latest;
        return latest.Trim();
    }

    public void Cancel()
    {
        generation++;
        running = false;
        StopRecorder();
    }
}

/// Lit la réponse à voix haute, phrase par phrase, pendant qu'elle arrive (spd-say ou espeak-ng).
internal sealed class Speaker
{
    private int spokenCount;
    private readonly Queue<(string Text, string Language)> queue = new();
    private readonly object gate = new();
    private Process? current;
    private bool working;
    private int generation;

    public static string? Tool => Tools.First("spd-say", "espeak-ng", "espeak");

    public void Reset()
    {
        lock (gate)
        {
            generation++;
            queue.Clear();
            try { if (current is { HasExited: false } p) p.Kill(); } catch { }
        }
        if (Tool == "spd-say") _ = Tools.Run("spd-say", ["-C"], 3);
        spokenCount = 0;
    }

    /// `text` est le texte affiché complet (il ne fait que grandir pendant le streaming).
    public void Update(string text, string language, bool final)
    {
        if (spokenCount >= text.Length) return;
        int? end = null;
        if (final) end = text.Length;
        else
        {
            int idx = text.LastIndexOfAny(['.', '!', '?', '\n', ':']);
            if (idx >= spokenCount) end = idx + 1;
        }
        if (end is not int e || e <= spokenCount) return;
        var chunk = text[spokenCount..e];
        spokenCount = e;
        var clean = chunk.Replace("**", "").Replace("`", "").Replace("#", "").Replace("\n- ", "\n").Trim();
        if (clean.Length == 0) return;
        lock (gate)
        {
            queue.Enqueue((clean, language));
            if (working) return;
            working = true;
        }
        _ = Task.Run(Work);
    }

    private void Work()
    {
        while (true)
        {
            (string Text, string Language) item;
            int gen;
            lock (gate)
            {
                if (queue.Count == 0) { working = false; return; }
                item = queue.Dequeue();
                gen = generation;
            }
            var tool = Tool;
            if (tool == null) { Log.Info("Synthèse vocale : installe speech-dispatcher (spd-say) ou espeak-ng"); lock (gate) { queue.Clear(); working = false; } return; }
            var lang = item.Language.Split('-', '_')[0].ToLowerInvariant();
            var psi = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (tool == "spd-say") { psi.ArgumentList.Add("-w"); psi.ArgumentList.Add("-l"); psi.ArgumentList.Add(lang); psi.ArgumentList.Add("-e"); }
            else { psi.ArgumentList.Add("-v"); psi.ArgumentList.Add(lang); psi.ArgumentList.Add("--stdin"); }
            try
            {
                var p = Process.Start(psi);
                if (p == null) continue;
                lock (gate)
                {
                    if (gen != generation) { try { p.Kill(); } catch { } continue; }
                    current = p;
                }
                p.StandardInput.Write(item.Text);
                p.StandardInput.Close();
                p.WaitForExit(120_000);
                lock (gate) current = null;
                p.Dispose();
            }
            catch (Exception e) { Log.Info($"Synthèse vocale : {e.Message}"); }
        }
    }
}
