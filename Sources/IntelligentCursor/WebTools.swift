import Foundation

/// Outils de recherche pour les questions d'actualité :
///  • `web_search` / `web_fetch` : outils serveur d'Anthropic (exécutés chez Anthropic, ~0,01 $ la recherche) ;
///  • `free_api` : appels GET vers des API publiques gratuites et sans clé (sélection inspirée de
///    github.com/public-apis/public-apis), exécutés par l'app, limités à une liste blanche de domaines.
enum WebTools {
    static var definitions: [[String: Any]] {
        var location: [String: Any] = ["type": "approximate", "timezone": TimeZone.current.identifier]
        if let region = Locale.current.region?.identifier, region.count == 2 { location["country"] = region }
        return [
            ["type": "web_search_20260318", "name": "web_search", "max_uses": 5, "user_location": location],
            ["type": "web_fetch_20260318", "name": "web_fetch", "max_uses": 3, "max_content_tokens": 20_000],
            [
                "name": "free_api",
                "description": freeAPIDescription,
                "input_schema": [
                    "type": "object",
                    "properties": ["url": ["type": "string", "description": "Full https URL of the GET request."]],
                    "required": ["url"],
                    "additionalProperties": false,
                ] as [String: Any],
                "strict": true,
                "eager_input_streaming": true,
            ],
        ]
    }

    /// Domaines autorisés pour `free_api` (aucune clé requise, données publiques).
    private static let allowedHosts: [String] = [
        "api.open-meteo.com", "geocoding-api.open-meteo.com", "air-quality-api.open-meteo.com",
        "api.frankfurter.dev", "api.frankfurter.app",
        "wikipedia.org", "wiktionary.org", "wikidata.org",
        "restcountries.com", "date.nager.at", "api.dictionaryapi.dev",
        "api.coingecko.com", "openlibrary.org", "hacker-news.firebaseio.com",
        "api.github.com", "timeapi.io",
        "geo.api.gouv.fr", "api-adresse.data.gouv.fr",
    ]

    private static let freeAPIDescription = """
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
    Prefer this tool over web_search when one of these APIs answers the question directly. \
    The response body is returned as text (truncated to about 12,000 characters).
    """

    /// Exécute un appel `free_api`. Renvoie (texte, erreur ?).
    static func runFreeAPI(_ input: [String: Any]) async -> (String, Bool) {
        guard let raw = input["url"] as? String, let url = URL(string: raw),
              url.scheme == "https", let host = url.host?.lowercased() else {
            return ("Error: invalid URL (https only).", true)
        }
        guard allowedHosts.contains(where: { host == $0 || host.hasSuffix("." + $0) }) else {
            return ("Error: host \(host) is not in the allowed list.", true)
        }
        var req = URLRequest(url: url, timeoutInterval: 12)
        req.setValue("IntelligentCursor/1.0", forHTTPHeaderField: "User-Agent")
        req.setValue("application/json", forHTTPHeaderField: "Accept")
        do {
            let (data, response) = try await URLSession.shared.data(for: req)
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            var text = String(decoding: data.prefix(60_000), as: UTF8.self)
            if text.count > 12_000 { text = String(text.prefix(12_000)) + "\n…[truncated]" }
            return status == 200 ? (text, false) : ("HTTP \(status): \(text.prefix(500))", true)
        } catch {
            return ("Error: \(error.localizedDescription)", true)
        }
    }

    /// Libellé court affiché dans la bulle pendant qu'un outil travaille.
    @MainActor
    static func activity(for block: [String: Any]) -> String? {
        switch (block["type"] as? String, block["name"] as? String) {
        case ("server_tool_use", "web_search"): return "Recherche sur le web…"
        case ("server_tool_use", "web_fetch"): return "Lecture d'une page…"
        case ("tool_use", "free_api"): return "Interroge une API publique…"
        default: return nil
        }
    }
}
