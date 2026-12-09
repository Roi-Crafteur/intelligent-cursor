using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace IntelligentCursor;

/// Conversations passées (historique local) : Claude peut les relire à la demande (outil `past_conversations`,
/// ou contexte joint pour les autres fournisseurs), et l'utilisateur peut en reprendre une depuis l'Historique.
/// Limité aux N derniers jours (Réglages › Général, 5 par défaut) ; rien en mode privé.
internal static class PastConversations
{
    public const string ToolName = "past_conversations";
    public const string Activity = "Relit tes conversations passées…";

    public static int Days => Prefs.HistoryContextDays;
    public static bool Enabled => Days > 0 && !Prefs.PrivateMode;

    private static DateTime Cutoff => DateTime.Now.AddDays(-Days);

    /// L'entrée est-elle assez récente pour être relue ou reprise ?
    public static bool IsRecent(HistoryEntry e) => Days > 0 && e.Date >= Cutoff;

    private static string Plural(int n) => n > 1 ? "s" : "";

    /// Outil « client » (exécuté ici) proposé à Claude.
    public static JsonObject Definition() => new()
    {
        ["name"] = ToolName,
        ["description"] = $"Read the user's previous conversations with you, from this app's local history (last {Days} day{Plural(Days)}): " +
            "their questions or agent tasks, and your answers or task summaries, grouped by conversation, most recent first. " +
            "Call it when the user refers to an earlier conversation or something done before that is not in the current conversation " +
            "(\"the previous discussion\", \"what you did earlier\", \"like last time\", \"yesterday\", \"la discussion précédente\", " +
            "\"ce que tu as fait tout à l'heure\"…). Don't call it otherwise.",
        ["input_schema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["query"] = new JsonObject { ["type"] = "string", ["description"] = "Keywords to look for, or an empty string for the most recent conversations." },
            },
            ["required"] = new JsonArray("query"),
            ["additionalProperties"] = false,
        },
        ["strict"] = true,
    };

    /// Exécute l'outil.
    public static string Run(JsonObject input, Guid? excluding) =>
        Enabled ? Digest(ClaudeClient.Str(input["query"]) ?? "", excluding) : "Past conversations are disabled by the user.";

    /// Texte lisible par Claude : conversations récentes (filtrées par mots-clés si `query` n'est pas vide).
    public static string Digest(string query, Guid? excluding, int maxChars = 18_000)
    {
        var recent = HistoryStore.Shared.Entries.ToList()
            .Where(e => IsRecent(e) && (e.Conversation == null || e.Conversation != excluding)).ToList();
        if (recent.Count == 0)
            return $"No past conversation in the last {Days} day{Plural(Days)} (the history is empty or private mode was on).";

        var words = Regex.Split(Fold(query), @"[^\p{L}\p{N}]+").Where(w => w.Length >= 3).ToList();
        var picked = recent;
        var header = $"Past conversations from the last {Days} day{Plural(Days)} (most recent first):";
        if (words.Count > 0)
        {
            var matching = recent.Where(e => { var hay = Fold(e.Question + " " + e.Answer); return words.Any(hay.Contains); }).ToList();
            if (matching.Count == 0) header = $"Nothing matches \"{query}\". " + header;
            else
            {
                // Conversations entières dès qu'un de leurs échanges correspond.
                var ids = matching.Select(Key).ToHashSet();
                picked = recent.Where(e => ids.Contains(Key(e))).ToList();
            }
        }

        var sb = new StringBuilder(header);
        int count = 0;
        foreach (var group in picked.GroupBy(Key))   // ordre de première apparition : la plus récente d'abord
        {
            var items = group.Reverse().ToList();     // chronologique
            var block = $"\n\n## Conversation of {items[0].Date.ToString("dddd d MMMM, HH:mm", CultureInfo.InvariantCulture)}\n" + Transcript(items);
            if (sb.Length + block.Length > maxChars)
            {
                if (count == 0) sb.Append(block.AsSpan(0, Math.Max(0, maxChars - sb.Length))).Append('…');
                sb.Append("\n\n[Older conversations omitted.]");
                break;
            }
            sb.Append(block);
            count++;
        }
        return sb.ToString();
    }

    /// Échanges, un par paragraphe (ordre chronologique).
    public static string Transcript(IEnumerable<HistoryEntry> items) => string.Join("\n", items.Select(e =>
        $"[{e.Date:HH:mm}] " + (e.Kind == "agent" ? "User's agent task: " : "User: ") + Clip(e.Question, 1200) + "\n"
        + (e.Kind == "agent" ? "Agent result: " : "Assistant: ") + Clip(e.Answer.Length == 0 ? "(no answer)" : e.Answer, 2500)));

    /// Les échanges de la conversation d'une entrée, du plus ancien au plus récent.
    public static List<HistoryEntry> Exchanges(HistoryEntry entry) =>
        entry.Conversation is Guid c
            ? HistoryStore.Shared.Entries.Where(e => e.Conversation == c).Reverse().ToList()
            : [entry];

    /// La question fait-elle référence à une conversation passée ? (pour les fournisseurs sans outils)
    public static bool MentionsPast(string question) => PastPattern.IsMatch(question.ToLowerInvariant().Replace('’', '\''));

    private static readonly Regex PastPattern = new(
        @"(discussion|conversation|échange|echange|session|question|tâche|tache|demande)s? (précédente?s?|precedente?s?|d'avant|d'hier|passée?s?|dernière|derniere)"
        + @"|(dernière|derniere|précédente|precedente) (discussion|conversation|fois|session)"
        + @"|tout à l'heure|tout a l'heure|l'autre jour|avant-hier|\bhier\b|précédemment|precedemment"
        + @"|ce (que tu as|qu'on a|que tu m'as|que j'ai) (fait|dit|vu|écrit|ecrit|demandé|demande|répondu|repondu|trouvé|trouve)"
        + @"|tu m'as (dit|répondu|repondu|expliqué|explique|donné|donne|montré|montre)|on (en )?a (parlé|parle|vu|fait)"
        + @"|\bprevious(ly)? (conversation|chat|discussion|session|answer|task)|last time|earlier today|\byesterday\b"
        + @"|what (you|we) (did|said|discussed|found)|you (told|showed) me",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string Key(HistoryEntry e) => (e.Conversation ?? e.Id).ToString();

    private static string Clip(string s, int max) => s.Length > max ? s[..max] + "…" : s;

    /// Minuscules sans accents (recherche par mots-clés).
    private static string Fold(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString();
    }
}
