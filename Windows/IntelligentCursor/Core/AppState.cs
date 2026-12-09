namespace IntelligentCursor;

internal enum Phase
{
    Idle,
    Listening,   // raccourci maintenu : on écoute et on filme
    Typing,      // barre de chat ouverte, en attente d'une question
    Thinking,    // requête envoyée, en attente du premier mot
    Answering,   // réponse en cours / terminée
    Error,
}

internal static class PhaseExt
{
    /// La barre de chat est ouverte.
    public static bool IsOpen(this Phase p) => p is Phase.Typing or Phase.Thinking or Phase.Answering or Phase.Error;
    /// La carte de réponse sous la barre est visible.
    public static bool ShowsCard(this Phase p) => p is Phase.Thinking or Phase.Answering or Phase.Error;
}

internal sealed record AgentStep(string Symbol, string Text)
{
    public Guid Id { get; } = Guid.NewGuid();
}

/// État partagé de l'interface (thread de l'interface uniquement). `Changed` signale chaque modification.
internal sealed class AppState
{
    public event Action<string>? Changed;

    private T Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return value;
        field = value;
        Changed?.Invoke(name);
        return value;
    }

    private Phase phase = Phase.Idle;
    public Phase Phase { get => phase; set => Set(ref phase, value); }
    private string question = "";
    public string Question { get => question; set => Set(ref question, value); }
    private string transcript = "";
    public string Transcript { get => transcript; set => Set(ref transcript, value); }
    private string answer = "";
    public string Answer { get => answer; set => Set(ref answer, value); }
    private bool isStreaming;
    public bool IsStreaming { get => isStreaming; set => Set(ref isStreaming, value); }
    private string? errorMessage;
    public string? ErrorMessage { get => errorMessage; set => Set(ref errorMessage, value); }
    private string? note;
    public string? Note { get => note; set => Set(ref note, value); }
    public double[] Levels { get; private set; } = new double[22];
    private int frameCount;
    public int FrameCount { get => frameCount; set => Set(ref frameCount, value); }
    private int pointCount;
    public int PointCount { get => pointCount; set => Set(ref pointCount, value); }
    private bool followUp;
    public bool FollowUp { get => followUp; set => Set(ref followUp, value); }
    private string modelName = "";
    public string ModelName { get => modelName; set => Set(ref modelName, value); }
    private string typed = "";
    public string Typed { get => typed; set => Set(ref typed, value); }
    private int focusField;
    /// Incrémenté pour demander le focus du champ.
    public int FocusField { get => focusField; set => Set(ref focusField, value); }
    private string? selection;
    /// Texte sélectionné dans l'app au premier plan au moment du déclenchement.
    public string? Selection { get => selection; set => Set(ref selection, value); }
    private string? finalAnswer;
    /// Réponse « pure » (balise <answer>) : champ à part, copiable avec Ctrl droit + C.
    public string? FinalAnswer { get => finalAnswer; set => Set(ref finalAnswer, value); }
    private string? activity;
    /// Ce que Claude fait en ce moment (recherche web, appel d'API…).
    public string? Activity { get => activity; set => Set(ref activity, value); }
    private int copyFlash;
    public int CopyFlash { get => copyFlash; set => Set(ref copyFlash, value); }
    private bool bubbleClickable;
    /// Maj maintenue au-dessus de la bulle traversante : elle devient cliquable.
    public bool BubbleClickable { get => bubbleClickable; set => Set(ref bubbleClickable, value); }

    // Modes (relus à chaque ouverture).
    private bool discreet;
    public bool Discreet { get => discreet; set => Set(ref discreet, value); }
    /// Une question silencieuse est en cours (son point est affiché).
    private bool silentActive;
    public bool SilentActive { get => silentActive; set => Set(ref silentActive, value); }
    private bool privateMode;
    public bool PrivateMode { get => privateMode; set => Set(ref privateMode, value); }
    private bool humanize;
    public bool Humanize { get => humanize; set => Set(ref humanize, value); }

    // Mode Agent.
    private bool agentArmed;
    /// La prochaine question est une tâche à exécuter.
    public bool AgentArmed { get => agentArmed; set => Set(ref agentArmed, value); }
    private bool agentRunning;
    public bool AgentRunning { get => agentRunning; set => Set(ref agentRunning, value); }
    public List<AgentStep> AgentSteps { get; private set; } = new();
    private string narration = "";
    public string Narration { get => narration; set => Set(ref narration, value); }
    private string? pendingApproval;
    public string? PendingApproval { get => pendingApproval; set => Set(ref pendingApproval, value); }
    private bool agentAuto;
    /// Actions exécutées sans confirmation.
    public bool AgentAuto { get => agentAuto; set => Set(ref agentAuto, value); }
    public bool IsAgentTask { get; set; }
    private bool agentPaused;
    /// L'agent attend que l'utilisateur le relance (il a la main sur la souris et le clavier).
    public bool AgentPaused { get => agentPaused; set => Set(ref agentPaused, value); }
    private bool agentCanResume;
    /// La tâche terminée ou arrêtée peut être relancée (la conversation de l'agent est gardée).
    public bool AgentCanResume { get => agentCanResume; set => Set(ref agentCanResume, value); }

    // Pièces jointes de la prochaine question.
    public List<Attachment> Attachments { get; private set; } = new();
    private int sentAttachments;
    /// Nombre de pièces jointes envoyées avec la question affichée.
    public int SentAttachments { get => sentAttachments; set => Set(ref sentAttachments, value); }

    public void AddAttachments(IEnumerable<string> paths)
    {
        bool changed = false;
        foreach (var p in paths)
        {
            if (Attachment.From(p) is not Attachment a) continue;
            if (Attachments.Any(x => string.Equals(x.Path, a.Path, StringComparison.OrdinalIgnoreCase))) continue;
            if (Attachments.Count >= 20) break;
            Attachments.Add(a);
            changed = true;
        }
        if (changed) Changed?.Invoke(nameof(Attachments));
    }

    public void RemoveAttachment(Attachment a)
    {
        if (Attachments.Remove(a)) Changed?.Invoke(nameof(Attachments));
    }

    /// Pièces jointes à envoyer maintenant (la liste est vidée).
    public List<Attachment> TakeAttachments()
    {
        var list = Attachments;
        Attachments = new();
        SentAttachments = list.Count;
        if (list.Count > 0) Changed?.Invoke(nameof(Attachments));
        return list;
    }

    // Orientation de l'interface autour du curseur (bords de l'écran).
    private bool growsLeft;
    public bool GrowsLeft { get => growsLeft; set => Set(ref growsLeft, value); }
    private bool growsUp;
    public bool GrowsUp { get => growsUp; set => Set(ref growsUp, value); }

    public bool CanType => Phase is Phase.Typing or Phase.Error || AgentPaused || (Phase == Phase.Answering && !IsStreaming && !AgentRunning);

    public void AddStep(AgentStep step)
    {
        AgentSteps.Add(step);
        Changed?.Invoke(nameof(AgentSteps));
    }

    public void ClearSteps()
    {
        AgentSteps = new();
        Changed?.Invoke(nameof(AgentSteps));
    }

    public void Reset(Phase to)
    {
        Phase = to;
        Question = "";
        Transcript = "";
        Answer = "";
        IsStreaming = false;
        ErrorMessage = null;
        Note = null;
        Levels = new double[Levels.Length];
        Changed?.Invoke(nameof(Levels));
        FrameCount = 0;
        PointCount = 0;
        Typed = "";
        AgentRunning = false;
        ClearSteps();
        Narration = "";
        PendingApproval = null;
        IsAgentTask = false;
        AgentPaused = false;
        AgentCanResume = false;
        Attachments = new();
        SentAttachments = 0;
        Changed?.Invoke(nameof(Attachments));
        Selection = null;
        FinalAnswer = null;
        Activity = null;
        Discreet = Prefs.Discreet;
        PrivateMode = Prefs.PrivateMode;
        Humanize = Prefs.Humanize;
        AgentArmed = Prefs.AgentMode;
    }

    public void PushLevel(double level)
    {
        var next = new double[Levels.Length];
        Array.Copy(Levels, 1, next, 0, Levels.Length - 1);
        next[^1] = level;
        Levels = next;
        Changed?.Invoke(nameof(Levels));
    }

    public void Fail(string message)
    {
        ErrorMessage = message;
        IsStreaming = false;
        Phase = Phase.Error;
    }
}
