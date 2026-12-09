using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IntelligentCursor;

/// Clés des réglages (même noms que sur Mac).
internal static class PrefKey
{
    public const string Model = "model", Effort = "effort", Language = "language", SpeakAnswers = "speakAnswers",
        Shortcut = "shortcut", VideoMode = "videoMode", Pointing = "pointing", CustomInstructions = "customInstructions",
        Discreet = "discreet", PrivateMode = "privateMode", AgentMode = "agentMode", AgentConfirm = "agentConfirm",
        WebSearch = "webSearch", ClickThrough = "clickThrough", UpdateRepo = "updateRepo", AutoUpdate = "autoUpdate",
        Humanize = "humanize", AutoSendSelection = "autoSendSelection", AgentModel = "agentModel", AgentFast = "agentFast", AttachExplorerSelection = "attachExplorerSelection",
        Bindings = "bindings", HistoryContextDays = "historyContextDays",
        RateLimitEnabled = "rateLimitEnabled", RateLimitPerMinute = "rateLimitPerMinute", DiscreetVisibility = "discreetVisibility",
        SilentEnabled = "silentEnabled", SilentQuestion = "silentQuestion", SilentDelivery = "silentDelivery",
        SilentTypingSpeed = "silentTypingSpeed", SilentHighlightStyle = "silentHighlightStyle",
        SilentNoteFont = "silentNoteFont", SilentNoteStrength = "silentNoteStrength",
        RateLimitPeriod = "rateLimitPeriod", RateLimitUnit = "rateLimitUnit", RateLimitMinGap = "rateLimitMinGap", VerboseLog = "verboseLog";
}

internal enum ModelChoice { Opus, Sonnet, Haiku }

/// Question silencieuse : ce qui arrive à la réponse (aucune bulle ne s'ouvre).
internal enum SilentDelivery { Hover, TypeOnClick, Copy, Agent, Highlight, Annotate }

/// Vitesse de frappe « humaine » de la question silencieuse.
internal enum TypingSpeed { Slow, Normal, Fast }

internal static class SilentDeliveryExt
{
    public static string Label(this SilentDelivery d) => d switch
    {
        SilentDelivery.Hover => "Survol",
        SilentDelivery.Highlight => "Surbrillance",
        SilentDelivery.Annotate => "Écrire à l'écran",
        SilentDelivery.TypeOnClick => "Écrire au clic",
        SilentDelivery.Copy => "Copier",
        _ => "Agent auto",
    };

    public static string Detail(this SilentDelivery d) => d switch
    {
        SilentDelivery.Hover => "Un petit point apparaît près du curseur. Passe la souris dessus pour lire la réponse ; clique dessus pour la copier.",
        SilentDelivery.Annotate => "Les réponses s'écrivent directement sur ton écran, lettre par lettre, à leur place : dans chaque case vide d'un tableau, chaque blanc, à côté de chaque question. Rien n'est tapé dans la page ; invisible des captures et partages d'écran. Échap efface tout (sinon au bout de 10 min).",
        SilentDelivery.Highlight => "La bonne réponse est très légèrement surlignée à l'écran (option, case, mot…). Le surlignage s'efface au premier clic, avec Échap ou au bout de 3 min. Si la réponse n'apparaît pas à l'écran, c'est le point au survol qui prend le relais.",
        SilentDelivery.TypeOnClick => "Quand la réponse est prête, clique dans un champ : elle s'y écrit toute seule, lettre par lettre, à la vitesse d'une personne. Échap arrête la frappe.",
        SilentDelivery.Copy => "La réponse est copiée dans le presse-papiers, sans rien afficher d'autre qu'un point qui s'éteint.",
        _ => "L'agent fait lui-même ce que demande l'écran (écrire, cocher, sélectionner), sans validation et sans rien envoyer à la fin. Fonctionne avec Claude. Échap l'arrête.",
    };

    public static string Label(this TypingSpeed t) => t switch
    {
        TypingSpeed.Slow => "Lente",
        TypingSpeed.Normal => "Normale",
        _ => "Rapide",
    };

    /// Délai moyen entre deux caractères, en millisecondes.
    public static double MeanDelay(this TypingSpeed t) => t switch
    {
        TypingSpeed.Slow => 210,
        TypingSpeed.Normal => 120,
        _ => 65,
    };
}

internal static class ModelChoiceExt
{
    public static string Id(this ModelChoice m) => m switch
    {
        ModelChoice.Opus => "claude-opus-5-5",
        ModelChoice.Sonnet => "claude-sonnet-5-5",
        _ => "claude-haiku-5-5",
    };

    public static string Label(this ModelChoice m) => m switch
    {
        ModelChoice.Opus => "Claude Opus 5.5 — le plus intelligent",
        ModelChoice.Sonnet => "Claude Sonnet 5.5 — équilibré",
        _ => "Claude Haiku 5.5 — le plus rapide",
    };

    public static string ShortName(this ModelChoice m) => m switch
    {
        ModelChoice.Opus => "Opus 5.5",
        ModelChoice.Sonnet => "Sonnet 5.5",
        _ => "Haiku 5.5",
    };

    public static ModelChoice FromId(string? id) => id switch
    {
        "claude-sonnet-5-5" => ModelChoice.Sonnet,
        "claude-haiku-5-5" => ModelChoice.Haiku,
        _ => ModelChoice.Opus,
    };
}

/// Réglages : %APPDATA%\IntelligentCursor\settings.json. Clé API chiffrée avec DPAPI (liée à ta session Windows).
internal static class Prefs
{
    private static readonly object Gate = new();
    internal static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IntelligentCursor");
    private static string FilePath => Path.Combine(Dir, "settings.json");
    private static string KeyPath => Path.Combine(Dir, "apikey.bin");
    private static JsonObject data = Load();

    /// Un réglage a changé (nom de la clé).
    public static event Action<string>? Changed;

    private static readonly Dictionary<string, object> Defaults = new()
    {
        [PrefKey.Model] = "claude-opus-5-5",
        [PrefKey.Effort] = "low",
        [PrefKey.Language] = "fr-FR",
        [PrefKey.SpeakAnswers] = false,
        [PrefKey.VideoMode] = true,
        [PrefKey.Pointing] = true,
        [PrefKey.Discreet] = false,
        [PrefKey.PrivateMode] = false,
        [PrefKey.AgentMode] = false,
        [PrefKey.AgentConfirm] = true,
        [PrefKey.WebSearch] = true,
        [PrefKey.ClickThrough] = true,
        [PrefKey.UpdateRepo] = "",
        [PrefKey.AutoUpdate] = true,
        [PrefKey.Humanize] = false,
        [PrefKey.AutoSendSelection] = true,
        [PrefKey.AgentModel] = "claude-opus-5-5",
        [PrefKey.AgentFast] = true,
        [PrefKey.AttachExplorerSelection] = true,
        [PrefKey.HistoryContextDays] = 5,
        [PrefKey.RateLimitEnabled] = false,
        [PrefKey.RateLimitPerMinute] = 10,
        [PrefKey.RateLimitPeriod] = 1,
        [PrefKey.RateLimitUnit] = 1,
        [PrefKey.RateLimitMinGap] = 0,
        [PrefKey.DiscreetVisibility] = 2,
        [PrefKey.SilentEnabled] = false,
        [PrefKey.SilentQuestion] = "",
        [PrefKey.SilentDelivery] = 0,
        [PrefKey.SilentTypingSpeed] = 1,
        [PrefKey.SilentHighlightStyle] = 0,
        [PrefKey.SilentNoteFont] = 0,
        [PrefKey.SilentNoteStrength] = 1,
        [PrefKey.VerboseLog] = false,
    };

    private static JsonObject Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject o) return o;
        }
        catch (Exception e) { Log.Error("Lecture des réglages", e); }
        return new JsonObject();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string json;
            lock (Gate) json = data.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) { Log.Error("Écriture des réglages", e); }
    }

    public static bool GetBool(string key)
    {
        lock (Gate)
        {
            if (data[key] is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        }
        return Defaults.TryGetValue(key, out var d) && d is bool db && db;
    }

    public static string GetString(string key)
    {
        lock (Gate)
        {
            if (data[key] is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        }
        return Defaults.TryGetValue(key, out var d) && d is string ds ? ds : "";
    }

    public static int GetInt(string key)
    {
        lock (Gate)
        {
            if (data[key] is JsonValue v && v.TryGetValue<int>(out var i)) return i;
        }
        return Defaults.TryGetValue(key, out var d) && d is int di ? di : 0;
    }

    public static JsonNode? GetNode(string key)
    {
        lock (Gate) return data[key]?.DeepClone();
    }

    public static void Set(string key, bool value) => SetNode(key, JsonValue.Create(value));
    public static void Set(string key, string value) => SetNode(key, JsonValue.Create(value));
    public static void Set(string key, int value) => SetNode(key, JsonValue.Create(value));

    public static void SetNode(string key, JsonNode? value)
    {
        lock (Gate)
        {
            if (value == null) data.Remove(key); else data[key] = value;
        }
        Save();
        Changed?.Invoke(key);
    }

    public static void Remove(string key) => SetNode(key, null);

    // MARK: Accès typés

    public static ModelChoice Model => ModelChoiceExt.FromId(GetString(PrefKey.Model));
    /// Modèle du mode Agent (un petit modèle s'arrête souvent trop tôt sur les tâches longues).
    public static ModelChoice AgentModel => ModelChoiceExt.FromId(GetString(PrefKey.AgentModel));
    /// Mode rapide d'Opus 5.5 pour l'agent : sortie jusqu'à 2,5× plus rapide, prix doublé.
    public static bool AgentFast => GetBool(PrefKey.AgentFast);
    /// Visibilité de la bulle en mode discret : 0 invisible, 1 semi-invisible, 2 semi-visible, 3 visible.
    public static int DiscreetVisibility
    {
        get => Math.Clamp(GetInt(PrefKey.DiscreetVisibility), 0, 3);
        set => Set(PrefKey.DiscreetVisibility, Math.Clamp(value, 0, 3));
    }
    /// Niveau de verre actuel : -1 hors mode discret, sinon DiscreetVisibility.
    public static int GlassLevel => Discreet ? DiscreetVisibility : -1;

    /// Question silencieuse (désactivée par défaut).
    public static bool SilentEnabled => GetBool(PrefKey.SilentEnabled);
    public static bool VerboseLog => GetBool(PrefKey.VerboseLog);
    public const string SilentDefaultQuestion = "Réponds à la question visible à l'écran (sous ou près du curseur).";
    public static string SilentQuestion => GetString(PrefKey.SilentQuestion).Trim() is { Length: > 0 } q ? q : SilentDefaultQuestion;
    public static SilentDelivery SilentDelivery => (SilentDelivery)Math.Clamp(GetInt(PrefKey.SilentDelivery), 0, 5);
    /// Indicateur de la surbrillance : 0 voile, 1 soulignement, 2 point.
    public static int SilentHighlightStyle => Math.Clamp(GetInt(PrefKey.SilentHighlightStyle), 0, 2);
    /// Écrire à l'écran : écriture manuscrite ou normale ; intensité 0 pâle, 1 normale, 2 forte.
    public static bool SilentNoteHandwritten => GetInt(PrefKey.SilentNoteFont) == 0;
    public static int SilentNoteStrength => Math.Clamp(GetInt(PrefKey.SilentNoteStrength), 0, 2);
    public static TypingSpeed SilentTypingSpeed => (TypingSpeed)Math.Clamp(GetInt(PrefKey.SilentTypingSpeed), 0, 2);

    /// Limite d'appels à l'API par minute (désactivée par défaut).
    public static bool RateLimitEnabled => GetBool(PrefKey.RateLimitEnabled);
    /// Nombre d'appels autorisés par période (clé historique « rateLimitPerMinute »).
    public static int RateLimitCount
    {
        get => Math.Clamp(GetInt(PrefKey.RateLimitPerMinute), 1, 10_000);
        set => Set(PrefKey.RateLimitPerMinute, Math.Clamp(value, 1, 10_000));
    }
    public static int RateLimitPeriod
    {
        get => Math.Clamp(GetInt(PrefKey.RateLimitPeriod), 1, 999);
        set => Set(PrefKey.RateLimitPeriod, Math.Clamp(value, 1, 999));
    }
    /// 0 secondes, 1 minutes, 2 heures.
    public static int RateLimitUnit
    {
        get => Math.Clamp(GetInt(PrefKey.RateLimitUnit), 0, 2);
        set => Set(PrefKey.RateLimitUnit, Math.Clamp(value, 0, 2));
    }
    /// Durée de la période, en secondes.
    public static double RateLimitWindow => RateLimitPeriod * (RateLimitUnit switch { 0 => 1, 1 => 60, _ => 3600 });
    /// Écart minimal entre deux appels, en secondes (0 = aucun).
    public static int RateLimitMinGap
    {
        get => Math.Clamp(GetInt(PrefKey.RateLimitMinGap), 0, 3600);
        set => Set(PrefKey.RateLimitMinGap, Math.Clamp(value, 0, 3600));
    }
    /// Nombre de jours d'historique que Claude peut relire ou reprendre (0 = jamais).
    public static int HistoryContextDays
    {
        get => Math.Clamp(GetInt(PrefKey.HistoryContextDays), 0, 90);
        set => Set(PrefKey.HistoryContextDays, Math.Clamp(value, 0, 90));
    }
    public static string Effort => GetString(PrefKey.Effort) is { Length: > 0 } e ? e : "low";
    public static string Language => GetString(PrefKey.Language) is { Length: > 0 } l ? l : "fr-FR";
    public static bool SpeakAnswers => GetBool(PrefKey.SpeakAnswers);
    public static bool VideoMode => GetBool(PrefKey.VideoMode);
    public static bool Pointing => GetBool(PrefKey.Pointing);
    public static string CustomInstructions => GetString(PrefKey.CustomInstructions);
    public static bool Discreet { get => GetBool(PrefKey.Discreet); set => Set(PrefKey.Discreet, value); }
    public static bool PrivateMode { get => GetBool(PrefKey.PrivateMode); set => Set(PrefKey.PrivateMode, value); }
    public static bool AgentMode { get => GetBool(PrefKey.AgentMode); set => Set(PrefKey.AgentMode, value); }
    /// Claude peut chercher sur le web et interroger des API publiques gratuites.
    public static bool WebSearch => GetBool(PrefKey.WebSearch);
    /// La bulle laisse passer la souris ; Maj pour cliquer.
    public static bool ClickThrough => GetBool(PrefKey.ClickThrough);
    /// Dépôt GitHub « propriétaire/nom » dont les Releases fournissent les mises à jour.
    /// Vide : le dépôt intégré à la compilation (scripts/release.sh le renseigne).
    public static string UpdateRepo => GetString(PrefKey.UpdateRepo).Trim() is { Length: > 0 } r ? r : BuiltInRepo;

    public static readonly string BuiltInRepo =
        typeof(Prefs).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateRepo")?.Value?.Trim() is { Length: > 0 } r ? r : "Roi-Crafteur/intelligent-cursor";
    public static bool AutoUpdate => GetBool(PrefKey.AutoUpdate);
    /// Texte surligné au déclenchement → envoyé tout de suite à Claude.
    public static bool AutoSendSelection => GetBool(PrefKey.AutoSendSelection);
    /// Fichiers / dossiers sélectionnés dans l'Explorateur au déclenchement → joints à la question.
    public static bool AttachExplorerSelection => GetBool(PrefKey.AttachExplorerSelection);
    public static bool Humanize { get => GetBool(PrefKey.Humanize); set => Set(PrefKey.Humanize, value); }
    /// false = l'agent agit automatiquement, sans demander.
    public static bool AgentConfirm { get => GetBool(PrefKey.AgentConfirm); set => Set(PrefKey.AgentConfirm, value); }

    // MARK: Clé API

    private static string? cachedKey;

    /// Clé API : fichier chiffré (DPAPI), puis variable d'environnement ANTHROPIC_API_KEY.
    public static string? ApiKey
    {
        get
        {
            cachedKey ??= ReadKey() ?? "";
            if (cachedKey.Length > 0) return cachedKey;
            var env = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
        }
    }

    public static void SaveApiKey(string key)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (string.IsNullOrEmpty(key))
            {
                if (File.Exists(KeyPath)) File.Delete(KeyPath);
            }
            else
            {
                var enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(KeyPath, enc);
            }
            cachedKey = key;
            Changed?.Invoke("apiKey");
        }
        catch (Exception e) { Log.Error("Enregistrement de la clé API", e); }
    }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("app.intelligentcursor.windows");

    private static string? ReadKey()
    {
        try
        {
            if (!File.Exists(KeyPath)) return null;
            var raw = ProtectedData.Unprotect(File.ReadAllBytes(KeyPath), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch (Exception e)
        {
            Log.Error("Lecture de la clé API", e);
            return null;
        }
    }
}
