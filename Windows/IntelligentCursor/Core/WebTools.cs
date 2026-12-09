using System.Net.Http;
using System.Text.Json.Nodes;

namespace IntelligentCursor;

/// Outils de recherche pour les questions d'actualité :
///  • `web_search` / `web_fetch` : outils serveur d'Anthropic (exécutés chez Anthropic, ~0,01 $ la recherche) ;
///  • `free_api` : appels GET vers des API publiques gratuites et sans clé (sélection inspirée de
///    github.com/public-apis/public-apis), exécutés par l'app, limités à une liste blanche de domaines.
internal static class WebTools
{
    public static JsonArray Definitions()
    {
        var location = new JsonObject { ["type"] = "approximate" };
        try
        {
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana)) location["timezone"] = iana;
            var region = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
            if (region.Length == 2) location["country"] = region;
        }
        catch { }
        return new JsonArray
        {
            new JsonObject { ["type"] = "web_search_20260318", ["name"] = "web_search", ["max_uses"] = 5, ["user_location"] = location },
            new JsonObject { ["type"] = "web_fetch_20260318", ["name"] = "web_fetch", ["max_uses"] = 3, ["max_content_tokens"] = 20000 },
            new JsonObject
            {
                ["name"] = "free_api",
                ["description"] = FreeApiDescription,
                ["input_schema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["url"] = new JsonObject { ["type"] = "string", ["description"] = "Full https URL of the GET request." },
                    },
                    ["required"] = new JsonArray("url"),
                    ["additionalProperties"] = false,
                },
                ["strict"] = true,
                ["eager_input_streaming"] = true,
            },
        };
    }

    /// Domaines autorisés pour `free_api` (aucune clé requise, données publiques).
    private static readonly string[] AllowedHosts =
    [
        "api.open-meteo.com", "geocoding-api.open-meteo.com", "air-quality-api.open-meteo.com",
        "api.frankfurter.dev", "api.frankfurter.app",
        "wikipedia.org", "wiktionary.org", "wikidata.org",
        "restcountries.com", "date.nager.at", "api.dictionaryapi.dev",
        "api.coingecko.com", "openlibrary.org", "hacker-news.firebaseio.com",
        "api.github.com", "timeapi.io",
        "geo.api.gouv.fr", "api-adresse.data.gouv.fr",
    ];

    private const string FreeApiDescription = """
        GET a free public JSON API (no key needed) for live data. Only these hosts are allowed:
        - Weather: https://api.open-meteo.com/v1/forecast?latitude=..&longitude=..&current=temperature_2m,weather_code,wind_speed_10m&daily=temperature_2m_max,temperature_2m_min,precipitation_sum&timezone=auto
        - Place → coordinates: https://geocoding-api.open-meteo.com/v1/search?name=Paris&count=1&language=fr
        - Air quality: https://air-quality-api.open-meteo.com/v1/air-quality?latitude=..&longitude=..&current=european_aqi
        - Exchange rates (ECB): https://api.frankfurter.dev/v1/latest?base=EUR&symbols=USD,GBP
        - Wikipedia summary: https://fr.wikipedia.org/api/rest_v1/page/summary/Tour_Eiffel ; search: https://fr.wikipedia.org/w/api.php?action=query&list=search&srsearch=...&format=json
        - Countries: https://restcountries.com/v3.1/name/france
        - Public holidays: https://date.nager.at/api/v3/PublicHolidays/2026/FR
        - English dictionary: https://api.dictionaryapi.dev/api/v2/entries/en/serendipity
        - Crypto prices: https://api.coingecko.com/api/v3/simple/price?ids=bitcoin,ethereum&vs_currencies=eur
        - Books: https://openlibrary.org/search.json?q=...
        - Hacker News: https://hacker-news.firebaseio.com/v0/topstories.json , /v0/item/<id>.json
        - GitHub: https://api.github.com/search/repositories?q=... , /repos/<owner>/<repo>/releases/latest
        - Time in a zone: https://timeapi.io/api/time/current/zone?timeZone=Europe/Paris
        - French towns / addresses: https://geo.api.gouv.fr/communes?nom=Lyon , https://api-adresse.data.gouv.fr/search/?q=...
        Prefer this tool over web_search when one of these APIs answers the question directly. The response body is returned as text (truncated to about 12,000 characters).
        """;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    /// Exécute un appel `free_api`. Renvoie (texte, erreur ?).
    public static async Task<(string, bool)> RunFreeApi(JsonObject input, CancellationToken ct)
    {
        var raw = ClaudeClient.Str(input["url"]);
        if (raw == null || !Uri.TryCreate(raw, UriKind.Absolute, out var url) || url.Scheme != "https")
            return ("Error: invalid URL (https only).", true);
        var host = url.Host.ToLowerInvariant();
        if (!AllowedHosts.Any(h => host == h || host.EndsWith("." + h)))
            return ($"Error: host {host} is not in the allowed list.", true);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "IntelligentCursor/1.0");
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var resp = await Http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (text.Length > 12000) text = text[..12000] + "\n…[truncated]";
            return resp.IsSuccessStatusCode ? (text, false) : ($"HTTP {(int)resp.StatusCode}: {text[..Math.Min(500, text.Length)]}", true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            return ($"Error: {e.Message}", true);
        }
    }

    /// Libellé court affiché dans la bulle pendant qu'un outil travaille.
    public static string? Activity(JsonObject block) =>
        (ClaudeClient.Str(block["type"]), ClaudeClient.Str(block["name"])) switch
        {
            ("server_tool_use", "web_search") => "Recherche sur le web…",
            ("server_tool_use", "web_fetch") => "Lecture d'une page…",
            ("tool_use", "free_api") => "Interroge une API publique…",
            _ => null,
        };
}
