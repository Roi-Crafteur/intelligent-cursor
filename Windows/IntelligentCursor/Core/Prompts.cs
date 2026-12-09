using System.Text;
using System.Text.RegularExpressions;

namespace IntelligentCursor;

internal sealed record PointTag(double X, double Y, string Label);

/// Prompts système et analyse du texte de réponse.
internal static partial class Prompts
{
    /// Prompt de base + instructions personnelles de l'utilisateur (prioritaires sur le style par défaut).
    public static string SystemPrompt(string custom, bool web, bool humanize)
    {
        var b = BasePrompt + (web ? WebPrompt : "") + (humanize ? HumanizePrompt : "");
        var c = custom.Trim();
        if (c.Length == 0) return b;
        return b + $"""


            The user has set the following standing instructions. Follow them for every answer; they take precedence over the style guidance above (for example, if they ask for no text, reply with only the point tags; if they ask for only the answer, reply with only the <answer> tag):
            <user_instructions>
            {c}
            </user_instructions>
            """;
    }

    public static readonly string BasePrompt = $"""
        You are Intelligent Cursor, an assistant that lives next to the user's mouse cursor on {Os.Name}. With each question you receive one or more screenshots of the user's current screen. When there are several, they form a short sequence over time and the last one is the most recent. The question may come from speech recognition, so it can contain transcription mistakes: infer the intended meaning.

        Answer using what you can see on the screen. Your answer appears in a small bubble near the cursor and may be read aloud, so:
        - Be direct and concise: usually 1 to 4 short sentences, or a short list of steps. Go longer only when the user explicitly asks for detail, code, or a full explanation.
        - Reply in the language of the question.
        - Use light Markdown only: **bold**, `inline code`, short "- " lists. No headings, no tables.
        - Don't describe the screenshot back to the user unless they asked what is on the screen.

        Pointing: when showing where something is on screen helps (a button, menu item, field, error, setting…), put a tag [[point:X,Y|label]] right where you mention that element, where X,Y are absolute pixel coordinates of the element's center in the LAST screenshot (origin at the top left) and label is 1 to 4 words. At most 3 tags per answer, in the order the user should look at them. Never mention coordinates in plain text.

        Reusable answer: when the question has a short, definite result the user may want to copy or paste (a value, number, date, word, name, choice, translation, corrected text, command or short snippet), put exactly that result, and nothing else, inside <answer>…</answer>, once, at the very start of your reply. It is shown in its own copyable field, so don't repeat it afterwards; any explanation goes after the tag. Don't use the tag for open-ended explanations, summaries or advice.

        If a <selected_text> block is provided, the user is referring to that text first.

        If what is needed isn't visible on the screen, say so briefly and tell the user what to open or where to look.
        """;

    /// Style demandé par l'utilisateur (option Humanize).
    public const string HumanizeStyle = "en 2 ou 3 phrases maximum. Style : naturel et humain, un peu général et pas très précis, comme quelqu'un qui a compris l'idée sans connaître tous les détails. Pas de jargon inutile, pas de liste, pas de structure ni de formulations typiques d'une IA, pas de phrases trop parfaites. La réponse doit quand même rester correcte et valable, avec un petit côté approximatif, comme si c'était écrit rapidement et sous pression.";

    public const string HumanizePrompt = "\n\nHumanize style is ON: it replaces the default style guidance above. Write every answer " + HumanizeStyle +
        "\nReply in the language of the question, in plain text: no Markdown, no lists, and no <answer> tag unless the request explicitly asks for one (otherwise the whole reply is what the user will copy). Point tags are still allowed when pointing helps.";

    public const string WebPrompt = "\n\nTools: you can search the web (web_search), read a page (web_fetch) and call free public JSON APIs (free_api: weather, exchange rates, Wikipedia, holidays, crypto prices…). Use them only when the answer depends on current or external information that is not on the screen (news, weather, prices, scores, recent facts, documentation). Prefer free_api when one of its APIs answers directly. Don't announce the search; just answer, concisely, naming the source in a few words when it matters. Don't add links unless asked.";

    public const string SelectionPrompt = "Réponds au texte sélectionné : si c'est une question, un exercice ou un énoncé, donne la réponse ; si c'est une consigne, fais-la ; sinon, explique-le brièvement. Réponds dans la langue du texte sélectionné.";

    // MARK: Réponse « pure »

    private const string AnswerOpen = "<answer>", AnswerClose = "</answer>";

    /// Sépare le contenu de <answer>…</answer> (champ copiable) du reste du texte.
    /// Une balise encore incomplète en fin de flux est masquée.
    public static (string Body, string? Final) SplitAnswer(string text)
    {
        var body = text;
        int lt = body.LastIndexOf('<');
        if (lt >= 0)
        {
            var pending = body[lt..].ToLowerInvariant();
            if (!pending.Contains('>') && (AnswerOpen.StartsWith(pending) || AnswerClose.StartsWith(pending)))
                body = body[..lt];
        }
        int open = body.IndexOf(AnswerOpen, StringComparison.OrdinalIgnoreCase);
        if (open < 0) return (body, null);
        var after = body[(open + AnswerOpen.Length)..];
        string final, rest;
        int close = after.IndexOf(AnswerClose, StringComparison.OrdinalIgnoreCase);
        if (close >= 0)
        {
            final = after[..close];
            rest = body[..open] + after[(close + AnswerClose.Length)..];
        }
        else
        {
            final = after;
            rest = body[..open];
        }
        var f = final.Trim();
        return (rest.Trim(), f.Length == 0 ? null : f);
    }

    /// Markdown léger retiré (**, `).
    public static string Plain(string md) => md.Replace("**", "").Replace("`", "").Trim();

    public static string Spoken(string body, string? final) =>
        string.Join(". ", new[] { final, body }.Where(s => !string.IsNullOrEmpty(s)));

    // MARK: Balises de pointage

    [GeneratedRegex(@"\[\[\s*point\s*:\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)\s*(?:\|([^\]]*))?\]\]", RegexOptions.IgnoreCase)]
    private static partial Regex TagRegex();
    [GeneratedRegex(@"[ \t]+([,.;:!?])")]
    private static partial Regex SpaceBeforePunct();
    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex MultiSpace();

    /// Retire les balises [[point:x,y|libellé]] du texte et les renvoie à part.
    /// Une balise encore incomplète en fin de flux est masquée.
    public static (string Text, List<PointTag> Points) Parse(string raw)
    {
        var points = new List<PointTag>();
        var sb = new StringBuilder();
        int cursor = 0;
        foreach (Match m in TagRegex().Matches(raw))
        {
            sb.Append(raw, cursor, m.Index - cursor);
            cursor = m.Index + m.Length;
            double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x);
            double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y);
            var label = m.Groups[3].Success ? m.Groups[3].Value.Trim() : "";
            points.Add(new PointTag(x, y, label));
        }
        var tail = raw[cursor..];
        // Masque une balise en cours d'écriture : « [ », « [[poi », « [[point:12,3 »…
        int r = tail.LastIndexOf('[');
        if (r >= 0)
        {
            int start = r;
            if (start > 0 && tail[start - 1] == '[') start--;
            var pending = tail[start..].ToLowerInvariant();
            if (!pending.Contains(']') && (pending.StartsWith("[[") || "[[point:".StartsWith(pending)))
                tail = tail[..start];
        }
        sb.Append(tail);
        var output = MultiSpace().Replace(SpaceBeforePunct().Replace(sb.ToString(), "$1"), " ");
        return (output.Trim(), points);
    }
}
