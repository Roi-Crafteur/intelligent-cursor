using System.Text.Json.Nodes;
using System.Windows.Threading;

namespace IntelligentCursor;

/// Orchestration : raccourci → capture(s) d'écran + voix/texte → Claude → bulle + pointeur + voix.
/// Tout s'exécute sur le thread de l'interface (les `await` y reviennent).
internal sealed class Assistant
{
    public readonly AppState State;
    public readonly HudWindow Overlay;
    public readonly PointerController Pointer = new();
    public Action OpenSettings = () => { };
    /// Fin d'une tâche en arrière-plan : (titre, texte) à afficher en notification.
    public Action<string, string> Notify = (_, _) => { };

    private readonly SpeechRecognizer speech = new();
    private readonly Speaker speaker = new();
    private readonly ClaudeClient client = new();

    private ScreenTarget? target;
    private List<Task<CapturedFrame?>> captureTasks = new();
    private DispatcherTimer? frameTimer;
    private CancellationTokenSource? streamCts;

    /// Historique de la conversation (ajout seulement), pour les questions de suivi.
    private readonly List<JsonObject> history = new();
    /// Même chose pour les autres fournisseurs (format Chat Completions, sans les captures des tours précédents).
    private readonly List<JsonObject> compatHistory = new();
    private DateTime lastExchange = DateTime.MinValue;
    private const double FollowUpWindow = 180;
    private const int MaxTurns = 6;
    /// Conversation en cours : relie ses échanges dans l'historique (pour la reprendre plus tard).
    private Guid conversationId = Guid.NewGuid();

    private string rawAnswer = "";
    private Task<string?>? selectionTask;
    private string? lastSentSelection;
    private bool tapInFlight;
    private bool pendingSeparator;
    /// Conteneur des outils serveur, gardé pour toute la conversation.
    private string? container;
    private int pointsHandled;
    private CapturedFrame? lastFrame;
    private TaskCompletionSource<Decision>? approval;
    private int autoHideGeneration;
    /// Agent de la dernière tâche (gardé pour la relancer) et pause en cours.
    private AgentRunner? agentRunner;
    private bool pauseRequested;
    private TaskCompletionSource<string>? resume;

    public Assistant(AppState state)
    {
        State = state;
        Overlay = new HudWindow(state, new HudActions
        {
            Submit = q => SubmitTyped(q),
            Close = Dismiss,
            Copy = CopyAnswer,
            Insert = InsertAnswer,
            Quick = Quick,
            NewConversation = NewConversation,
            ToggleAgent = ToggleAgent,
            ToggleHumanize = ToggleHumanize,
            Approve = Approve,
            Attach = paths => State.AddAttachments(paths),
            RemoveAttachment = a => State.RemoveAttachment(a),
            PauseAgent = PauseOrResumeAgent,
            StopAgent = StopAgent,
        });
        // Limite d'appels atteinte : la bulle affiche l'attente.
        RateLimiter.OnWait = s => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (State.Phase != Phase.Thinking && !State.IsStreaming && !State.AgentRunning) return;
            State.Activity = s is int n ? $"Limite d'appels atteinte · reprise dans {RateLimiter.Format(n)}…" : null;
        });
        speech.OnPartial = t => State.Transcript = t;
        speech.OnLevel = l => State.PushLevel(l);
        speech.Warm(Prefs.Language);
    }

    private bool HasConversation => !Prefs.PrivateMode && ActiveHistory.Count > 0
        && (DateTime.Now - lastExchange).TotalSeconds < FollowUpWindow && ActiveHistory.Count < MaxTurns * 2;

    private List<JsonObject> ActiveHistory => ProviderInfo.Current == Provider.Anthropic ? history : compatHistory;

    // MARK: - Déclencheurs

    /// Raccourci maintenu : le curseur devient verre, suit la souris, écoute et filme.
    public async void HoldStarted()
    {
        // Pendant une tâche de l'agent, le raccourci ne l'interrompt pas (Échap ou « Arrêter » pour ça).
        if (State.AgentRunning) return;
        if (!Preflight()) return;
        ClaudeClient.WarmUp();
        Interrupt();
        Overlay.RememberForeground();
        var files = ExplorerFiles();
        State.Reset(Phase.Listening);
        State.FollowUp = HasConversation;
        State.AddAttachments(files);
        bool allowCopy = !Overlay.IsKey;
        var sel = SelectionReader.ReadAsync(allowCopy);
        selectionTask = sel;
        _ = sel.ContinueWith(t =>
        {
            if (State.Phase == Phase.Listening && selectionTask == sel) State.Selection = t.Result;
        }, TaskScheduler.FromCurrentSynchronizationContext());
        Overlay.Present(following: true, interactive: false);
        StartCapturing(Prefs.VideoMode);

        try
        {
            await speech.StartAsync(Prefs.Language);
            if (State.Phase != Phase.Listening) speech.Cancel();
        }
        catch (Exception e)
        {
            if (State.Phase != Phase.Listening) return;
            StopCapturing();
            ShowError(e.Message);
        }
    }

    public async void HoldEnded()
    {
        if (State.Phase != Phase.Listening) return;
        StopCapturing();
        var text = await speech.StopAsync();
        var sel = selectionTask != null ? await selectionTask : null;
        if (State.Phase != Phase.Listening) return;
        State.Selection = sel;
        if (text.Length == 0)
        {
            // Rien entendu : du texte surligné est envoyé tout de suite, sinon la barre de chat s'ouvre.
            if (!AskSelectionIfAny()) OpenBar();
        }
        else Ask(text);
    }

    public void HoldCancelled()
    {
        if (State.Phase != Phase.Listening) return;
        speech.Cancel();
        Dismiss();
    }

    /// Appui bref (ou double appui) : la barre de chat s'ouvre à côté du curseur.
    public async void Tapped()
    {
        // Agent en pause : le double appui donne le clavier à la bulle pour écrire une précision.
        if (State.AgentPaused) { Overlay.Open(key: true); State.FocusField++; return; }
        if (tapInFlight || State.AgentRunning) return;
        tapInFlight = true;
        try
        {
            bool bubbleOpen = State.CanType && State.Typed.Length == 0 && State.Phase != Phase.Error;
            bool allowCopy = !Overlay.IsKey;
            if (!Overlay.IsKey) Overlay.RememberForeground();
            var files = Overlay.IsKey ? [] : ExplorerFiles();
            var sel = Prefs.AutoSendSelection && !Prefs.AgentMode && files.Count == 0 ? await SelectionReader.ReadAsync(allowCopy) : null;
            // Bulle ouverte : un nouveau surlignage est envoyé ; sinon le double appui ferme la bulle.
            if (bubbleOpen && files.Count == 0 && (sel == null || sel == lastSentSelection)) { Dismiss(); return; }
            OpenFromTap(sel, files);
        }
        finally { tapInFlight = false; }
    }

    private void OpenFromTap(string? selection, List<string> files)
    {
        if (!Preflight()) return;
        ClaudeClient.WarmUp();
        Interrupt();
        State.Reset(Phase.Typing);
        State.FollowUp = HasConversation;
        State.Selection = selection;
        State.AddAttachments(files);
        StartCapturing(false);
        // Du texte est surligné : appel immédiat à Claude, sans prendre le clavier de la page.
        if (Prefs.AutoSendSelection && !State.AgentArmed && State.Selection != null)
        {
            Overlay.Present(following: false, interactive: true, key: false);
            AskSelectionIfAny();
            return;
        }
        Overlay.Present(following: false, interactive: true, key: true);
        State.FocusField++;
    }

    /// Envoie directement le texte surligné. Renvoie false s'il n'y en a pas (ou si l'option est coupée).
    private bool AskSelectionIfAny()
    {
        if (!Prefs.AutoSendSelection || State.AgentArmed || State.Selection is not string sel) return false;
        var flat = sel.Replace("\r", "").Replace("\n", " ");
        Log.Info($"Sélection envoyée directement ({sel.Length} caractères)");
        lastSentSelection = sel;
        Ask(Prompts.SelectionPrompt, $"« {(flat.Length > 70 ? flat[..70] + "…" : flat)} »", forceQuestion: true);
        return true;
    }

    private void OpenBar()
    {
        State.Phase = Phase.Typing;
        Overlay.Open(key: true);
        State.FocusField++;
    }

    public void SubmitTyped(string q, string? display = null, bool forceQuestion = false)
    {
        if (State.AgentPaused)
        {
            State.Typed = "";
            ResumeAgent(q);
            return;
        }
        if (captureTasks.Count == 0)
        {
            // Question de suivi : nouvelle capture de l'écran (la bulle n'y apparaît pas).
            target = ScreenTarget.UnderMouse();
            CaptureFrame();
        }
        State.Typed = "";
        Ask(q, display, forceQuestion);
    }

    /// Raccourci d'action rapide : sur le texte surligné (sinon ce qui est sous le curseur), réponse immédiate.
    public async void QuickFromHotkey(QuickAction a)
    {
        if (tapInFlight || State.AgentRunning) return;
        tapInFlight = true;
        try
        {
            bool allowCopy = !Overlay.IsKey;
            if (!Overlay.IsKey) Overlay.RememberForeground();
            var sel = await SelectionReader.ReadAsync(allowCopy);
            if (!Preflight()) return;
            ClaudeClient.WarmUp();
            Interrupt();
            State.Reset(Phase.Typing);
            State.FollowUp = HasConversation;
            State.Selection = sel;
            StartCapturing(false);
            Overlay.Present(following: false, interactive: true, key: false);
            Quick(a);
        }
        finally { tapInFlight = false; }
    }

    /// Ouvre la barre pour écrire, même si du texte est surligné (il est joint à la question).
    public async void OpenTypingBar()
    {
        if (tapInFlight || State.AgentRunning) return;
        tapInFlight = true;
        try
        {
            bool allowCopy = !Overlay.IsKey;
            if (!Overlay.IsKey) Overlay.RememberForeground();
            var files = Overlay.IsKey ? [] : ExplorerFiles();
            var sel = files.Count == 0 ? await SelectionReader.ReadAsync(allowCopy) : null;
            if (!Preflight()) return;
            ClaudeClient.WarmUp();
            Interrupt();
            State.Reset(Phase.Typing);
            State.FollowUp = HasConversation;
            State.Selection = sel;
            State.AddAttachments(files);
            StartCapturing(false);
            Overlay.Present(following: false, interactive: true, key: true);
            State.FocusField++;
        }
        finally { tapInFlight = false; }
    }

    /// Action rapide (Traduire, Résumer…) : jamais exécutée par l'agent.
    public void Quick(QuickAction a) => SubmitTyped(a.Prompt(State.Selection != null), a.Title(), forceQuestion: true);

    /// Entrée : valide l'action de l'agent en attente. Renvoie true si elle a été consommée.
    public bool ReturnKey()
    {
        if (State.PendingApproval == null) return false;
        Approve(Decision.Allow);
        return true;
    }

    /// Le bouton Agent de la barre n'arme l'agent que pour cette bulle (rien n'est enregistré).
    public void ToggleAgent()
    {
        State.AgentArmed = !State.AgentArmed;
        State.FocusField++;
    }

    /// Option Humanize : enregistrée, s'applique dès la prochaine question.
    public void ToggleHumanize()
    {
        Prefs.Humanize = !Prefs.Humanize;
        State.Humanize = Prefs.Humanize;
        State.FocusField++;
    }

    public void Approve(Decision d)
    {
        if (d == Decision.Always)
        {
            Prefs.AgentConfirm = false;
            State.AgentAuto = true;
        }
        var a = approval;
        approval = null;
        a?.TrySetResult(d);
    }

    /// Renvoie true si l'Échap a servi à fermer l'interface.
    public bool Escape()
    {
        if (State.Phase == Phase.Idle) return false;
        Dismiss();
        return true;
    }

    public void OutsideClick(int x, int y)
    {
        if (!State.Phase.IsOpen() || State.IsStreaming || State.AgentRunning || State.Phase == Phase.Thinking || !Overlay.IsMeasured) return;
        if (!Overlay.Contains(x, y)) Dismiss();
    }

    public void Dismiss()
    {
        Interrupt();
        speech.Cancel();
        StopCapturing();
        captureTasks.Clear();
        State.Phase = Phase.Idle;
        Overlay.Hide();
    }

    /// « /bg tâche » : l'agent travaille en arrière-plan, sans écran ni souris ; la bulle se ferme tout de suite.
    private async void StartBackground(string task)
    {
        if (task.Length == 0)
        {
            State.Typed = "/bg ";
            ShowError("Écris la tâche après /bg, par exemple : /bg convertis les PNG du Bureau en JPEG.");
            return;
        }
        if (Prefs.ApiKey is not string apiKey)
        {
            ShowError("Les tâches en arrière-plan fonctionnent avec Claude : ajoute une clé Anthropic dans Réglages › Intelligence.");
            return;
        }
        StopCapturing();
        captureTasks = new();
        var attached = State.TakeAttachments();
        // Juste après des questions : la tâche en reçoit le fil.
        var preface = new List<JsonObject>();
        var earlier = HistoryStore.Shared.Entries.Where(e => e.Conversation == conversationId).Reverse().ToList();
        if (HasConversation && earlier.Count > 0)
            preface.Add(new JsonObject
            {
                ["type"] = "text",
                ["text"] = "The conversation so far with the user (for context; the task below is what to do now):\n<conversation>\n"
                    + PastConversations.Transcript(earlier) + "\n</conversation>",
            });
        else conversationId = Guid.NewGuid();
        var conversation = conversationId;
        var modelName = Prefs.AgentModel.ShortName();
        Dismiss();
        int n = BackgroundAgent.Shared.Count + 1;
        Toast.Show($"En arrière-plan{(n > 1 ? $" ({n} tâches)" : "")} : {(task.Length > 60 ? task[..60] + "…" : task)}", Icons.Clock, 2500);
        var parts = Attachments.ClaudeBlocks(await ReadAttachments(attached)).ToList();
        BackgroundAgent.Shared.Start(task, preface.Concat(parts).ToList(), apiKey, (summary, ok, actions) =>
        {
            if (!Prefs.PrivateMode)
                HistoryStore.Shared.Add(new HistoryEntry
                {
                    Kind = "agent", Question = "/bg " + task, Answer = summary, Model = modelName + " · arrière-plan",
                    Captures = actions, Conversation = conversation,
                }, null);
            Notify(ok ? "Tâche en arrière-plan terminée" : "Tâche en arrière-plan interrompue",
                (task.Length > 60 ? task[..60] + "…" : task) + "\n" + (summary.Length > 200 ? summary[..200] + "…" : summary));
        });
    }

    /// Reprend une conversation de l'historique : ses derniers échanges redeviennent le contexte,
    /// et la barre s'ouvre pour la suite.
    public void ResumeConversation(HistoryEntry entry)
    {
        if (State.AgentRunning || !PastConversations.IsRecent(entry)) return;
        var id = entry.Conversation ?? Guid.NewGuid();
        if (entry.Conversation == null) HistoryStore.Shared.Link(entry.Id, id);
        // Texte seulement (pas les captures d'alors), et de quoi poser encore quelques questions.
        var items = PastConversations.Exchanges(entry).Where(PastConversations.IsRecent).TakeLast(MaxTurns - 2).ToList();
        history.Clear();
        compatHistory.Clear();
        foreach (var e in items)
        {
            var q = (e.Kind == "agent" ? "(Agent task) " : "") + e.Question;
            var a = e.Answer.Length == 0 ? "(no answer)" : e.Answer;
            history.Add(new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = q }) });
            history.Add(new JsonObject { ["role"] = "assistant", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = a }) });
            compatHistory.Add(new JsonObject { ["role"] = "user", ["content"] = q });
            compatHistory.Add(new JsonObject { ["role"] = "assistant", ["content"] = a });
        }
        container = null;
        conversationId = id;
        lastExchange = DateTime.Now;
        agentRunner = null;
        Log.Info($"Conversation reprise ({items.Count} échanges)");
        OpenTypingBar();
    }

    public void NewConversation()
    {
        history.Clear();
        compatHistory.Clear();
        container = null;
        conversationId = Guid.NewGuid();
        lastExchange = DateTime.MinValue;
        State.FollowUp = false;
        Dismiss();
    }

    // MARK: - Capture

    private bool Preflight()
    {
        if (!ProviderInfo.HasCredentials)
        {
            Log.Error($"Pas de clé API ({ProviderInfo.Current.ShortName()})");
            OpenSettings();
            return false;
        }
        return true;
    }

    private void StartCapturing(bool video)
    {
        target = ScreenTarget.UnderMouse();
        captureTasks = new();
        CaptureFrame();
        if (!video) return;
        // Mode « vidéo » : une image toutes les 1,5 s tant que le raccourci est maintenu (4 max).
        frameTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        frameTimer.Tick += (_, _) => { if (captureTasks.Count < 4) CaptureFrame(); };
        frameTimer.Start();
    }

    private void StopCapturing()
    {
        frameTimer?.Stop();
        frameTimer = null;
    }

    private void CaptureFrame()
    {
        if (target is not ScreenTarget t) return;
        var task = Task.Run<CapturedFrame?>(() =>
        {
            try { return ScreenCapturer.Capture(t); }
            catch (Exception e) { Log.Error("Capture d'écran", e); return null; }
        });
        captureTasks.Add(task);
        State.FrameCount = captureTasks.Count;
    }

    // MARK: - Question → Claude

    private async void Ask(string question, string? display = null, bool forceQuestion = false)
    {
        if (!forceQuestion && BackgroundAgent.Command(question) is string bgTask) { StartBackground(bgTask); return; }
        if (State.AgentArmed && !forceQuestion) { RunAgent(question, resume: State.AgentCanResume && agentRunner != null); return; }
        var provider = ProviderInfo.Current;
        var apiKey = provider.Key();
        if (!provider.IsReady()) { OpenSettings(); return; }
        StopCapturing();
        State.Question = display ?? question;
        State.FinalAnswer = null;
        State.Activity = null;
        State.Answer = "";
        State.Note = null;
        State.Phase = Phase.Thinking;
        State.IsStreaming = true;
        var model = Prefs.Model;
        State.ModelName = provider == Provider.Anthropic ? model.ShortName() : provider.ModelLabel();
        Overlay.Open(key: false);
        // Question envoyée : la bulle rend le clavier à l'app (la page retrouve le focus)
        // et redevient traversante pour la souris. Maj-clic sur la barre pour une question de suivi.
        Overlay.ReleaseKey();
        Pointer.Hide();
        speaker.Reset();
        rawAnswer = "";
        pendingSeparator = false;
        pointsHandled = 0;

        var tasks = captureTasks;
        captureTasks = new();
        var attached = State.TakeAttachments();
        var cts = new CancellationTokenSource();
        streamCts = cts;
        var ct = cts.Token;
        try
        {
            var frames = new List<CapturedFrame>();
            foreach (var t in tasks) if (await t is CapturedFrame f) frames.Add(f);
            if (ct.IsCancellationRequested) return;
            if (frames.Count == 0)
            {
                ShowError("Impossible de capturer l'écran.");
                return;
            }
            lastFrame = frames[^1];
            State.FrameCount = frames.Count;
            var parts = await ReadAttachments(attached);
            if (ct.IsCancellationRequested) return;

            if (provider != Provider.Anthropic)
            {
                await AskCompatible(provider, apiKey, question, frames, parts, ct);
                return;
            }
            if (!HasConversation) { history.Clear(); container = null; conversationId = Guid.NewGuid(); }
            var userMessage = new JsonObject { ["role"] = "user", ["content"] = Content(question, frames, parts) };
            // Messages de cet échange : question, puis réponses et résultats d'outils éventuels.
            var turn = new List<JsonObject> { userMessage };
            bool web = Prefs.WebSearch;
            var system = Prompts.SystemPrompt(Prefs.CustomInstructions, web, State.Humanize);

            ClaudeClient.Result result;
            int rounds = 0;
            while (true)
            {
                rounds++;
                pendingSeparator = true;
                result = await client.StreamAsync(apiKey!, model, Prefs.Effort, system, history.Concat(turn).ToList(),
                    QuestionTools(web), ct, Receive, BlockStarted, container);
                if (ct.IsCancellationRequested) return;
                container = result.Container ?? container;
                var blocks = Cleaned(result.Content);
                var uses = blocks.Where(b => ClaudeClient.Str(b["type"]) == "tool_use").ToList();
                // Recherche serveur interrompue : on renvoie la réponse telle quelle, le serveur reprend.
                if (result.StopReason == "pause_turn" && rounds < 8)
                {
                    turn.Add(Message("assistant", blocks));
                    continue;
                }
                // Appel d'une API publique : exécuté ici, puis on relance.
                if (result.StopReason == "tool_use" && uses.Count > 0 && rounds < 8)
                {
                    turn.Add(Message("assistant", blocks));
                    turn.Add(new JsonObject { ["role"] = "user", ["content"] = await RunTools(result.Content, conversationId, ct) });
                    continue;
                }
                if (blocks.Count > 0) turn.Add(Message("assistant", blocks));
                break;
            }
            State.Activity = null;
            Finish(result, turn);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (ct.IsCancellationRequested) return;
            Log.Error("Question", e);
            ShowError(e is ClaudeException or ProviderException ? e.Message : $"Connexion impossible : {e.Message}");
        }
    }

    // MARK: - Question → autre fournisseur (API compatible OpenAI)

    private async Task AskCompatible(Provider provider, string? key, string question, List<CapturedFrame> frames,
        List<AttachmentPart> parts, CancellationToken ct)
    {
        var model = provider.Model();
        if (model.Length == 0)
        {
            ShowError($"Choisis un modèle {provider.ShortName()} dans Réglages › Intelligence.");
            return;
        }
        if (!HasConversation) { compatHistory.Clear(); conversationId = Guid.NewGuid(); }
        // Pas de recherche web ici : elle passe par les outils serveur d'Anthropic.
        var system = Prompts.SystemPrompt(Prefs.CustomInstructions, false, State.Humanize);
        var (attachedText, attachedImages) = Attachments.CompatParts(parts);
        var context = (attachedText.Length > 0 ? attachedText + "\n\n" : "") + Context(question, frames);
        // Pas d'outils ici : si la question parle d'une conversation passée, on la joint directement
        // (sans la garder dans l'historique de la conversation).
        var sent = context;
        if (PastConversations.Enabled && PastConversations.MentionsPast(question))
            sent = $"<past_conversations>\n{PastConversations.Digest("", conversationId, 12_000)}\n</past_conversations>\n\n" + context;
        var user = new JsonObject { ["role"] = "user", ["content"] = CompatContent(provider, sent, frames, attachedImages) };
        bool withoutImages = false;
        CompatClient.Result result;
        try
        {
            result = await CompatClient.StreamAsync(provider, key, model, system, compatHistory.Append(user).ToList(), ct, Receive);
        }
        catch (ProviderException e) when (e.ImagesRejected && rawAnswer.Length == 0 && !ct.IsCancellationRequested)
        {
            // Modèle sans vision : on repose la question sans la capture d'écran.
            Log.Info($"{provider.ShortName()} : images refusées, nouvel essai sans capture ({e.Message})");
            withoutImages = true;
            user["content"] = sent + "\n\n(No screenshot: this model cannot read images. Answer from the question alone and do not output point tags.)";
            result = await CompatClient.StreamAsync(provider, key, model, system, compatHistory.Append(user).ToList(), ct, Receive);
        }
        if (ct.IsCancellationRequested) return;

        State.Activity = null;
        State.IsStreaming = false;
        if (State.Phase == Phase.Thinking) State.Phase = Phase.Answering;
        if (result.Text.Trim().Length == 0)
        {
            ShowError($"{provider.ShortName()} n'a rien répondu ({result.FinishReason ?? "réponse vide"}). Essaie un autre modèle.");
            return;
        }
        if (Speaks) speaker.Update(Prompts.Spoken(State.Answer, State.FinalAnswer), Prefs.Language, true);
        ScheduleAutoHide();
        if (withoutImages) State.Note = $"Ce modèle ne lit pas les images : réponse sans capture d'écran. Choisis un modèle « vision » pour qu'il voie ton écran.";
        else if (result.FinishReason == "length") State.Note = "Réponse coupée (limite de longueur du modèle).";
        Record("question", State.FrameCount, lastFrame?.Jpeg);
        if (State.PrivateMode) return;
        // Historique sans images : les tours suivants envoient leur propre capture.
        compatHistory.Add(new JsonObject { ["role"] = "user", ["content"] = context });
        compatHistory.Add(new JsonObject { ["role"] = "assistant", ["content"] = result.Text });
        lastExchange = DateTime.Now;
    }

    private static JsonNode CompatContent(Provider provider, string context, List<CapturedFrame> frames,
        List<(string Mime, byte[] Data)> extraImages)
    {
        var parts = new JsonArray();
        var images = extraImages.Concat(frames.Select(f => (Mime: "image/jpeg", Data: f.Jpeg)));
        foreach (var (mime, data) in images)
        {
            var dataUrl = $"data:{mime};base64," + Convert.ToBase64String(data);
            // Mistral attend l'URL directement, les autres un objet { url }.
            JsonNode image = provider == Provider.Mistral ? JsonValue.Create(dataUrl) : new JsonObject { ["url"] = dataUrl };
            parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = image });
        }
        parts.Add(new JsonObject { ["type"] = "text", ["text"] = context });
        return parts;
    }

    private static JsonObject Message(string role, List<JsonObject> blocks) =>
        new() { ["role"] = role, ["content"] = new JsonArray(blocks.Select(b => (JsonNode)b.DeepClone()).ToArray()) };

    /// Blocs de réponse à renvoyer dans l'historique : champs internes et blocs texte vides retirés.
    private static List<JsonObject> Cleaned(List<JsonObject> content) =>
        content.Select(AgentRunner.Clean)
            .Where(b => !(ClaudeClient.Str(b["type"]) == "text" && string.IsNullOrEmpty(ClaudeClient.Str(b["text"]))))
            .ToList();

    /// Outils des questions : web (si activé) et conversations passées (si autorisées).
    private static JsonArray? QuestionTools(bool web)
    {
        var tools = web ? WebTools.Definitions() : new JsonArray();
        if (PastConversations.Enabled) tools.Add(PastConversations.Definition());
        return tools.Count > 0 ? tools : null;
    }

    private static async Task<JsonArray> RunTools(List<JsonObject> content, Guid conversation, CancellationToken ct)
    {
        var results = new JsonArray();
        foreach (var use in content.Where(b => ClaudeClient.Str(b["type"]) == "tool_use"))
        {
            var id = ClaudeClient.Str(use["id"]) ?? "";
            string text;
            bool isError;
            if (use["_invalid"] is JsonValue) (text, isError) = ("Error: the tool input was not valid JSON.", true);
            else if (ClaudeClient.Str(use["name"]) == PastConversations.ToolName)
                (text, isError) = (PastConversations.Run(use["input"] as JsonObject ?? new JsonObject(), conversation), false);
            else if (ClaudeClient.Str(use["name"]) == "free_api")
                (text, isError) = await WebTools.RunFreeApi(use["input"] as JsonObject ?? new JsonObject(), ct);
            else (text, isError) = ("Error: unknown tool.", true);
            Log.Info($"Outil {ClaudeClient.Str(use["name"]) ?? "?"} → {(isError ? "erreur" : "ok")}");
            results.Add(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = text, ["is_error"] = isError });
        }
        return results;
    }

    private void BlockStarted(JsonObject block)
    {
        bool past = ClaudeClient.Str(block["type"]) == "tool_use" && ClaudeClient.Str(block["name"]) == PastConversations.ToolName;
        if ((past ? PastConversations.Activity : WebTools.Activity(block)) is string a)
        {
            State.Activity = a;
            if (State.Phase == Phase.Answering && State.Answer.Length == 0 && State.FinalAnswer == null) State.Phase = Phase.Thinking;
        }
        else if (ClaudeClient.Str(block["type"]) == "text") State.Activity = null;
    }

    private JsonArray Content(string question, List<CapturedFrame> frames, List<AttachmentPart> parts)
    {
        var blocks = new JsonArray();
        foreach (var b in Attachments.ClaudeBlocks(parts)) blocks.Add(b);
        var start = frames[0].CapturedAt;
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            if (frames.Count > 1)
            {
                var dt = (f.CapturedAt - start).TotalSeconds;
                blocks.Add(new JsonObject { ["type"] = "text", ["text"] = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Screenshot {i + 1}/{frames.Count} (t=+{dt:0.0}s)") });
            }
            blocks.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(f.Jpeg) },
            });
        }
        blocks.Add(new JsonObject { ["type"] = "text", ["text"] = Context(question, frames) });
        return blocks;
    }

    /// Texte joint aux captures : taille, position de la souris, sélection, puis la question.
    private string Context(string question, List<CapturedFrame> frames)
    {
        var last = frames[^1];
        var context = $"Last screenshot size: {last.Width}x{last.Height} px.";
        if (frames.Count > 1) context = $"{frames.Count} screenshots, in order. " + context;
        if (last.CursorInImage is { } c)
            context += $" The user's mouse cursor is at ({c.X}, {c.Y}) in it — \"this\", \"here\" or \"ça\" usually refers to what is under or near the cursor.";
        if (!Prefs.Pointing) context += " Pointing is disabled: do not output point tags.";
        if (State.Selection is string sel)
            context += $"\n\nText currently selected by the user in the frontmost app (\"this\", \"ça\" refers to it):\n<selected_text>\n{sel}\n</selected_text>";
        return $"{context}\n\nQuestion: {question}";
    }

    private void Receive(string delta)
    {
        if (State.Phase is not (Phase.Thinking or Phase.Answering)) return;
        if (pendingSeparator)
        {
            pendingSeparator = false;
            if (rawAnswer.Length > 0 && !rawAnswer.EndsWith('\n')) rawAnswer += "\n\n";
        }
        rawAnswer += delta;
        if (State.Phase == Phase.Thinking) State.Phase = Phase.Answering;
        State.Activity = null;
        var (tagged, points) = Prompts.Parse(rawAnswer);
        var (display, final) = Prompts.SplitAnswer(tagged);
        State.Answer = display;
        State.FinalAnswer = final;
        State.PointCount = points.Count;

        if (Prefs.Pointing && lastFrame is CapturedFrame frame && points.Count > pointsHandled)
        {
            foreach (var p in points.Skip(pointsHandled))
            {
                var (x, y) = frame.ScreenPoint(p.X, p.Y);
                Pointer.Enqueue(x, y, State.Discreet ? "" : p.Label);
            }
            pointsHandled = points.Count;
        }
        if (Speaks) speaker.Update(Prompts.Spoken(display, final), Prefs.Language, false);
    }

    private void Finish(ClaudeClient.Result result, List<JsonObject> turn)
    {
        State.IsStreaming = false;
        if (State.Phase == Phase.Thinking) State.Phase = Phase.Answering;
        if (Speaks) speaker.Update(Prompts.Spoken(State.Answer, State.FinalAnswer), Prefs.Language, true);
        ScheduleAutoHide();

        if (result.StopReason == "refusal")
        {
            State.Note = "Claude a refusé de répondre à cette demande.";
            if (State.Answer.Length == 0 && State.FinalAnswer == null) State.Answer = "Je ne peux pas aider avec ça.";
            return;
        }
        if (result.Model is string used && !used.StartsWith(Prefs.Model.Id()))
            State.Note = $"Réponse fournie par {used} (modèle de repli).";
        // On garde les réponses telles quelles (blocs de réflexion et résultats d'outils compris).
        if (turn.Count <= 1 || ClaudeClient.Str(turn[^1]["role"]) != "assistant") return;
        Record("question", State.FrameCount, lastFrame?.Jpeg);
        if (State.PrivateMode) return;
        history.AddRange(turn);
        lastExchange = DateTime.Now;
    }

    private void ShowError(string message)
    {
        StopCapturing();
        State.Fail(message);
        if (Overlay.IsVisible) Overlay.Open(key: false);
        else Overlay.Present(following: false, interactive: true);
    }

    private bool Speaks => Prefs.SpeakAnswers && !State.Discreet;

    /// Historique local, sauf en mode privé.
    private void Record(string kind, int captures, byte[]? screenshot)
    {
        if (State.PrivateMode || State.Question.Length == 0) return;
        var answer = string.Join("\n\n", new[] { State.FinalAnswer, State.Answer }.Where(s => !string.IsNullOrEmpty(s)));
        var entry = new HistoryEntry { Kind = kind, Question = State.Question, Answer = answer, Model = State.ModelName, Captures = captures, Conversation = conversationId };
        HistoryStore.Shared.Add(entry, screenshot);
    }

    /// Mode discret : la réponse s'efface seule après quelques secondes (sauf si la souris est dessus).
    private async void ScheduleAutoHide()
    {
        if (!State.Discreet) return;
        int gen = ++autoHideGeneration;
        await Task.Delay(10_000);
        if (gen != autoHideGeneration || State.Phase != Phase.Answering || State.IsStreaming || State.AgentRunning) return;
        var p = Native.Cursor;
        if (Overlay.Contains(p.X, p.Y) || State.Typed.Length > 0) ScheduleAutoHide();
        else Dismiss();
    }

    // MARK: - Mode Agent

    /// Fichiers / dossiers sélectionnés dans l'Explorateur au premier plan (si l'option est active).
    private static List<string> ExplorerFiles() => Prefs.AttachExplorerSelection ? ExplorerSelection.Read() : [];

    private async Task<List<AttachmentPart>> ReadAttachments(List<Attachment> attached)
    {
        if (attached.Count == 0) return [];
        State.Activity = attached.Count > 1 ? $"Je lis les {attached.Count} pièces jointes…" : $"Je lis {attached[0].Name}…";
        var parts = await Task.Run(() => Attachments.Read(attached));
        State.Activity = null;
        return parts;
    }

    // MARK: - Pause, arrêt et relance de l'agent

    /// Raccourci Pause : en cours → pause ; en pause → reprise ; tâche finie ou arrêtée → relance.
    public void PauseOrResumeAgent()
    {
        if (State.AgentPaused) { ResumeAgent(State.Typed); return; }
        if (State.AgentRunning)
        {
            if (pauseRequested) return;
            pauseRequested = true;
            State.Narration = "Pause demandée : je m'arrête après l'action en cours…";
            Log.Info("Agent : pause demandée");
            return;
        }
        if (State.AgentCanResume && agentRunner != null && State.Phase != Phase.Idle)
        {
            var note = State.Typed.Trim();
            State.Typed = "";
            RunAgent(note, resume: true);
        }
    }

    private void ResumeAgent(string note)
    {
        if (!State.AgentPaused) return;
        Log.Info("Agent : reprise");
        pauseRequested = false;
        State.AgentPaused = false;
        State.Typed = "";
        State.Narration = note.Trim().Length > 0 ? $"Reprise : « {note.Trim()} »" : "Reprise…";
        Overlay.ReleaseKey();      // le clavier revient à l'app où l'agent travaille
        var r = resume;
        resume = null;
        r?.TrySetResult(note);
    }

    /// Appelé par l'agent avant chaque action.
    private async Task<string?> WaitIfPaused(CancellationToken ct)
    {
        if (!pauseRequested) return null;
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        resume = tcs;
        State.AgentPaused = true;
        State.Narration = "";
        Overlay.PassThrough = false;
        Log.Info("Agent : en pause");
        try { return await tcs.Task.WaitAsync(ct); }
        finally
        {
            pauseRequested = false;
            State.AgentPaused = false;
        }
    }

    /// Arrête l'agent mais garde sa conversation : le raccourci Pause (ou une nouvelle consigne) le relance.
    public void StopAgent()
    {
        if (!State.AgentRunning) return;
        Log.Info("Agent : arrêté par l'utilisateur");
        approval?.TrySetResult(Decision.Stop);
        approval = null;
        streamCts?.Cancel();
        streamCts = null;
        pauseRequested = false;
        resume = null;
        Overlay.PassThrough = false;
        Pointer.Hide();
        State.PendingApproval = null;
        State.AgentPaused = false;
        State.AgentRunning = false;
        State.IsStreaming = false;
        State.Narration = "";
        State.Phase = Phase.Answering;
        var key = Command.PauseAgent.ShortcutLabel();
        State.Answer = "Agent arrêté." + (key != null ? $" Appuie sur {key} pour le relancer" : " Écris une consigne pour le relancer") +
            " (tu peux d'abord écrire une précision ici).";
        State.AgentCanResume = agentRunner != null;
    }

    private async void RunAgent(string task, bool resume = false)
    {
        if (Prefs.ApiKey is not string apiKey)
        {
            if (ProviderInfo.Current == Provider.Anthropic) OpenSettings();
            else ShowError("Le mode Agent fonctionne avec Claude : ajoute aussi une clé Anthropic dans Réglages › Intelligence (tes questions resteront sur " + ProviderInfo.Current.ShortName() + ").");
            return;
        }
        if (agentRunner == null) resume = false;
        Log.Info(resume ? "Agent : relance" : $"Agent : nouvelle tâche ({(Prefs.AgentConfirm ? "avec validation" : "AUTOMATIQUE")})");
        StopCapturing();
        State.Question = resume ? (task.Length > 0 ? task : "Continuer la tâche") : task;
        State.Answer = "";
        State.Note = null;
        State.Phase = Phase.Thinking;
        State.IsStreaming = true;
        State.IsAgentTask = true;
        State.AgentRunning = true;
        State.AgentCanResume = false;
        State.AgentPaused = false;
        pauseRequested = false;
        if (!resume) State.ClearSteps();
        State.Narration = "";
        var model = Prefs.AgentModel;
        State.ModelName = model.ShortName();
        Overlay.Open(key: false);
        Overlay.ReleaseKey();      // le clavier doit revenir à l'app où l'agent va travailler
        Pointer.Hide();
        speaker.Reset();

        var tasks = captureTasks;
        captureTasks = new();
        var attached = State.TakeAttachments();
        var tgt = target ?? ScreenTarget.UnderMouse();
        // Nouvelle tâche juste après des questions (ou une conversation reprise) : l'agent en reçoit le fil.
        var preface = new List<JsonObject>();
        if (!resume)
        {
            var earlier = HistoryStore.Shared.Entries.Where(e => e.Conversation == conversationId).Reverse().ToList();
            if (HasConversation && earlier.Count > 0)
                preface.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = "The conversation so far with the user (for context; the task below is what to do now):\n<conversation>\n"
                        + PastConversations.Transcript(earlier) + "\n</conversation>",
                });
            else conversationId = Guid.NewGuid();
        }
        var cts = new CancellationTokenSource();
        streamCts = cts;
        var ct = cts.Token;
        try
        {
            var frames = new List<CapturedFrame>();
            foreach (var t in tasks) if (await t is CapturedFrame f) frames.Add(f);
            if (ct.IsCancellationRequested) return;
            if (frames.Count == 0 && !resume)
            {
                State.AgentRunning = false;
                ShowError("Impossible de capturer l'écran.");
                return;
            }
            var first = frames.Count > 0 ? frames[^1] : null;
            var parts = preface.Concat(Attachments.ClaudeBlocks(await ReadAttachments(attached))).ToList();
            if (ct.IsCancellationRequested) return;
            State.AgentAuto = !Prefs.AgentConfirm;
            var runner = resume && agentRunner != null ? agentRunner : new AgentRunner(tgt, first!, Prefs.AgentConfirm)
            {
                OnStep = step =>
                {
                    if (State.Phase == Phase.Thinking) State.Phase = Phase.Answering;
                    State.AddStep(step);
                },
                OnNarration = text =>
                {
                    if (State.Phase == Phase.Thinking) State.Phase = Phase.Answering;
                    var lastLine = text.Split('\n').LastOrDefault(l => l.Trim().Length > 0) ?? text;
                    State.Narration = lastLine.Trim();
                },
                Approve = RequestApproval,
                SetPassThrough = on => Overlay.PassThrough = on,
                WaitIfPaused = WaitIfPaused,
            };
            agentRunner = runner;
            // L'agent a besoin d'un minimum de réflexion pour agir correctement.
            var effort = Prefs.Effort == "low" ? "medium" : Prefs.Effort;
            var outcome = resume
                ? await runner.Continue(task, parts, ct)
                : await runner.Run(task, parts, apiKey, model, effort, Prefs.CustomInstructions, Prefs.AgentFast, ct);
            if (ct.IsCancellationRequested) return;
            Log.Info($"Agent : terminé ({outcome.Actions} actions{(outcome.Refused ? ", refus" : "")})");
            State.AgentRunning = false;
            State.IsStreaming = false;
            State.Phase = Phase.Answering;
            State.Narration = "";
            State.Answer = outcome.Summary.Length == 0 ? "C'est fait." : outcome.Summary;
            if (outcome.Refused) State.Note = "Claude a refusé d'effectuer cette tâche.";
            State.AgentCanResume = !outcome.Refused;
            Record("agent", outcome.Actions, first?.Jpeg);
            ScheduleAutoHide();
        }
        catch (OperationCanceledException)
        {
            // Arrêt depuis la demande de validation : on garde la conversation pour une relance.
            if (State.AgentRunning && streamCts == cts) StopAgent();
        }
        catch (Exception e)
        {
            if (ct.IsCancellationRequested) return;
            Log.Error("Agent", e);
            State.AgentRunning = false;
            State.AgentPaused = false;
            ShowError(e is ClaudeException ? e.Message : $"L'agent s'est arrêté : {e.Message}");
            State.AgentCanResume = true;
        }
    }

    private async Task<Decision> RequestApproval(string description, (int X, int Y)? point)
    {
        if (State.Phase == Phase.Thinking) State.Phase = Phase.Answering;
        State.PendingApproval = description;
        if (point is { } p) { Pointer.Hide(); Pointer.Enqueue(p.X, p.Y, ""); }
        var tcs = new TaskCompletionSource<Decision>(TaskCreationOptions.RunContinuationsAsynchronously);
        approval = tcs;
        var decision = await tcs.Task;
        State.PendingApproval = null;
        Pointer.Hide();
        return decision;
    }

    private void Interrupt()
    {
        Approve(Decision.Stop);
        pauseRequested = false;
        resume = null;
        State.AgentRunning = false;
        State.AgentPaused = false;
        Overlay.PassThrough = false;
        streamCts?.Cancel();
        streamCts = null;
        speaker.Reset();
        Pointer.Hide();
    }

    /// Texte à copier ou insérer : la réponse pure si Claude l'a balisée, sinon toute la réponse sans Markdown.
    private string ReusableText => State.FinalAnswer is { Length: > 0 } f ? f : Prompts.Plain(State.Answer);

    public void CopyAnswer()
    {
        var text = ReusableText;
        if (text.Length == 0) return;
        if (ClipboardHelper.SetText(text)) State.CopyFlash++;
    }

    /// Colle la réponse dans le champ actif de l'app au premier plan (remplace la sélection s'il y en a une).
    public async void InsertAnswer()
    {
        var text = ReusableText;
        if (text.Length == 0) return;
        Overlay.ReleaseKey();
        Dismiss();
        await Task.Delay(150);
        await Paster.Paste(text);
    }
}
