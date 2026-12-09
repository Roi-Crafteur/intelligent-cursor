using System.Speech.Synthesis;
using Microsoft.Win32;
using NAudio.Wave;
using Windows.Media.SpeechRecognition;
using WinRecognizer = Windows.Media.SpeechRecognition.SpeechRecognizer;

namespace IntelligentCursor;

/// Dictée en direct : micro → reconnaissance vocale de Windows (texte provisoire pendant que tu parles).
/// Les callbacks sont renvoyés sur le thread de l'interface.
internal sealed class SpeechRecognizer
{
    public Action<string> OnPartial = _ => { };
    public Action<double> OnLevel = _ => { };

    private WinRecognizer? recognizer;
    private WaveIn? meter;
    private string committed = "";
    private string latest = "";
    private bool running;
    private int generation;
    private readonly System.Windows.Threading.Dispatcher ui = System.Windows.Application.Current.Dispatcher;

    /// Erreur « confidentialité vocale non acceptée » : la reconnaissance en ligne est désactivée.
    private const int PrivacyDeclined = unchecked((int)0x80045509);

    public static bool MicrophoneAllowed => ConsentAllowed("microphone");

    /// Paramètres › Confidentialité › Voix › Reconnaissance vocale en ligne.
    public static bool OnlineSpeechAllowed
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy");
                return k?.GetValue("HasAccepted") is int v && v == 1;
            }
            catch { return false; }
        }
    }

    private static bool ConsentAllowed(string capability)
    {
        try
        {
            var root = $@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{capability}";
            using var k = Registry.CurrentUser.OpenSubKey(root);
            if (k?.GetValue("Value") is string v && v == "Deny") return false;
            using var np = Registry.CurrentUser.OpenSubKey(root + @"\NonPackaged");
            if (np?.GetValue("Value") is string n && n == "Deny") return false;
            return true;
        }
        catch { return true; }
    }

    public static bool LanguageInstalled(string tag)
    {
        try
        {
            return WinRecognizer.SupportedTopicLanguages.Any(l => string.Equals(l.LanguageTag, tag, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    private string? recognizerLanguage;
    private bool accepting;

    /// Reconnaissance préparée une seule fois par langue (la compilation prend ~1 s), puis réutilisée.
    private async Task<WinRecognizer> Prepare(string language)
    {
        if (recognizer != null && recognizerLanguage == language) return recognizer;
        DisposeRecognizer();
        WinRecognizer rec;
        try
        {
            rec = LanguageInstalled(language)
                ? new WinRecognizer(new Windows.Globalization.Language(language))
                : new WinRecognizer();
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"La reconnaissance vocale n'est pas disponible ({e.Message}). Installe la langue « {language} » avec la reconnaissance vocale dans Paramètres › Heure et langue › Langue.");
        }
        rec.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictation"));
        rec.ContinuousRecognitionSession.AutoStopSilenceTimeout = TimeSpan.FromSeconds(60);
        rec.HypothesisGenerated += (_, e) =>
        {
            var h = e.Hypothesis?.Text ?? "";
            ui.BeginInvoke(() =>
            {
                if (!accepting) return;
                latest = Join(committed, h);
                OnPartial(latest);
            });
        };
        rec.ContinuousRecognitionSession.ResultGenerated += (_, e) =>
        {
            var t = e.Result?.Text ?? "";
            ui.BeginInvoke(() =>
            {
                if (!accepting) return;
                committed = Join(committed, t);
                latest = committed;
                OnPartial(latest);
            });
        };
        var compiled = await rec.CompileConstraintsAsync();
        if (compiled.Status != SpeechRecognitionResultStatus.Success)
        {
            rec.Dispose();
            throw new InvalidOperationException(compiled.Status == SpeechRecognitionResultStatus.NetworkFailure
                ? "La reconnaissance vocale a besoin d'Internet." : $"Reconnaissance vocale indisponible ({compiled.Status}).");
        }
        recognizer = rec;
        recognizerLanguage = language;
        Log.Info($"Reconnaissance vocale prête ({rec.CurrentLanguage.LanguageTag})");
        return rec;
    }

    /// Prépare la reconnaissance à l'avance (au lancement), pour que le premier mot ne soit pas perdu.
    public async void Warm(string language)
    {
        try { await Prepare(language); } catch (Exception e) { Log.Info($"Reconnaissance vocale : {e.Message}"); }
    }

    public async Task StartAsync(string language)
    {
        Cancel();
        int gen = ++generation;
        committed = "";
        latest = "";
        running = true;
        accepting = true;
        StartMeter();
        try
        {
            var rec = await Prepare(language);
            if (gen != generation) return;
            if (rec.State != SpeechRecognizerState.Idle)
            {
                try { await rec.ContinuousRecognitionSession.CancelAsync(); } catch { }
                if (gen != generation) return;
            }
            await rec.ContinuousRecognitionSession.StartAsync();
            if (gen != generation) { try { _ = rec.ContinuousRecognitionSession.CancelAsync(); } catch { } }
        }
        catch (Exception e)
        {
            if (gen == generation) { running = false; accepting = false; StopMeter(); }
            DisposeRecognizer();
            if (e.HResult == PrivacyDeclined)
                throw new InvalidOperationException("Active « Reconnaissance vocale en ligne » dans Paramètres Windows › Confidentialité › Voix (onglet Autorisations des réglages). En attendant, double-appuie pour écrire.");
            if (e is InvalidOperationException) throw;
            throw new InvalidOperationException($"Micro ou reconnaissance vocale indisponible : {e.Message}. Vérifie l'accès au micro dans Paramètres Windows › Confidentialité › Microphone.");
        }
    }

    private static string Join(string a, string b) =>
        string.IsNullOrWhiteSpace(a) ? b.Trim() : string.IsNullOrWhiteSpace(b) ? a.Trim() : a.Trim() + " " + b.Trim();

    /// Arrête l'écoute et attend (au plus ~1,2 s) la transcription finale.
    public async Task<string> StopAsync()
    {
        if (!running) return latest.Trim();
        running = false;
        int gen = ++generation;
        StopMeter();
        var rec = recognizer;
        if (rec != null && rec.State != SpeechRecognizerState.Idle)
        {
            try
            {
                var stop = rec.ContinuousRecognitionSession.StopAsync().AsTask();
                await Task.WhenAny(stop, Task.Delay(1200));
                await Task.Delay(30);   // derniers résultats renvoyés sur l'interface
            }
            catch { }
        }
        if (gen == generation) accepting = false;
        return latest.Trim();
    }

    public void Cancel()
    {
        generation++;
        running = false;
        accepting = false;
        StopMeter();
        var rec = recognizer;
        if (rec == null) return;
        try { if (rec.State != SpeechRecognizerState.Idle) _ = rec.ContinuousRecognitionSession.CancelAsync(); } catch { }
    }

    private void DisposeRecognizer()
    {
        var rec = recognizer;
        recognizer = null;
        recognizerLanguage = null;
        if (rec == null) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            try { rec.Dispose(); } catch { }
        });
    }

    // MARK: Niveau du micro (onde affichée pendant l'écoute)

    private void StartMeter()
    {
        try
        {
            var w = new WaveIn { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 50 };
            w.DataAvailable += (_, e) =>
            {
                int n = e.BytesRecorded / 2;
                if (n == 0) return;
                double sum = 0;
                for (int i = 0; i < n; i++)
                {
                    double s = BitConverter.ToInt16(e.Buffer, i * 2) / 32768.0;
                    sum += s * s;
                }
                double rms = Math.Sqrt(sum / n);
                double db = 20 * Math.Log10(Math.Max(rms, 0.00001));
                double level = Math.Clamp((db + 50) / 40, 0, 1);
                ui.BeginInvoke(() => { if (running) OnLevel(level); });
            };
            w.StartRecording();
            meter = w;
        }
        catch (Exception e) { Log.Info($"Niveau du micro indisponible : {e.Message}"); }
    }

    private void StopMeter()
    {
        var m = meter;
        meter = null;
        if (m == null) return;
        try { m.StopRecording(); } catch { }
        try { m.Dispose(); } catch { }
    }
}

/// Lit la réponse à voix haute, phrase par phrase, pendant qu'elle arrive.
internal sealed class Speaker
{
    private SpeechSynthesizer? synth;
    private bool outputSet;
    private int spokenCount;

    public void Reset()
    {
        try { synth?.SpeakAsyncCancelAll(); } catch { }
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
        Speak(chunk, language);
    }

    private void Speak(string raw, string language)
    {
        var clean = raw.Replace("**", "").Replace("`", "").Replace("#", "").Replace("\n- ", "\n").Trim();
        if (clean.Length == 0) return;
        try
        {
            var synth = this.synth ??= new SpeechSynthesizer();
            if (!outputSet) { synth.SetOutputToDefaultAudioDevice(); outputSet = true; }
            var voice = synth.GetInstalledVoices()
                .FirstOrDefault(v => v.Enabled && v.VoiceInfo?.Culture?.Name.Equals(language, StringComparison.OrdinalIgnoreCase) == true)
                ?? synth.GetInstalledVoices().FirstOrDefault(v => v.Enabled &&
                    v.VoiceInfo?.Culture?.TwoLetterISOLanguageName == language[..2]);
            if (voice?.VoiceInfo?.Name is string vn && synth.Voice?.Name != vn) synth.SelectVoice(vn);
            synth.Rate = 1;
            synth.SpeakAsync(clean);
        }
        catch (Exception e) { Log.Info($"Synthèse vocale : {e.Message}"); }
    }
}
