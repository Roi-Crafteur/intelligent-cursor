import Foundation

/// Fournisseur d'IA pour les questions (Réglages › Intelligence).
/// Claude passe par l'API Messages d'Anthropic (toutes les fonctions) ; les autres par une API
/// « compatible OpenAI » (/v1/chat/completions) : texte et capture d'écran, sans recherche web ni mode Agent.
enum Provider: String, CaseIterable, Identifiable {
    case anthropic, openai, gemini, nvidia, mistral, groq, deepseek, xai, openrouter, local, custom

    var id: String { rawValue }

    var label: String {
        switch self {
        case .anthropic: return "Claude (Anthropic)"
        case .openai: return "ChatGPT (OpenAI)"
        case .gemini: return "Gemini (Google)"
        case .nvidia: return "NVIDIA NIM"
        case .mistral: return "Mistral AI"
        case .groq: return "Groq"
        case .deepseek: return "DeepSeek"
        case .xai: return "Grok (xAI)"
        case .openrouter: return "OpenRouter"
        case .local: return "Local (Ollama, LM Studio…)"
        case .custom: return "Autre (compatible OpenAI)"
        }
    }

    var shortName: String {
        switch self {
        case .anthropic: return "Claude"
        case .openai: return "ChatGPT"
        case .gemini: return "Gemini"
        case .nvidia: return "NVIDIA"
        case .mistral: return "Mistral"
        case .groq: return "Groq"
        case .deepseek: return "DeepSeek"
        case .xai: return "Grok"
        case .openrouter: return "OpenRouter"
        case .local: return "Local"
        case .custom: return "API"
        }
    }

    /// Adresse de l'API compatible OpenAI (modifiable dans les réglages).
    var defaultURL: String {
        switch self {
        case .openai: return "https://api.openai.com/v1"
        case .gemini: return "https://generativelanguage.googleapis.com/v1beta/openai"
        case .nvidia: return "https://integrate.api.nvidia.com/v1"
        case .mistral: return "https://api.mistral.ai/v1"
        case .groq: return "https://api.groq.com/openai/v1"
        case .deepseek: return "https://api.deepseek.com/v1"
        case .xai: return "https://api.x.ai/v1"
        case .openrouter: return "https://openrouter.ai/api/v1"
        case .local: return "http://localhost:11434/v1"
        case .anthropic, .custom: return ""
        }
    }

    /// Modèle proposé par défaut (« Charger la liste » donne les modèles réellement disponibles).
    var defaultModel: String {
        switch self {
        case .openai: return "gpt-5"
        case .gemini: return "gemini-2.5-flash"
        case .nvidia: return "meta/llama-4-maverick-17b-128e-instruct"
        case .mistral: return "mistral-medium-latest"
        case .groq: return "meta-llama/llama-4-scout-17b-16e-instruct"
        case .deepseek: return "deepseek-chat"
        case .xai: return "grok-4"
        case .openrouter: return "openai/gpt-5"
        case .local: return "gemma3"
        case .anthropic, .custom: return ""
        }
    }

    /// Page où créer une clé.
    var keyURL: URL? {
        let s: String
        switch self {
        case .anthropic: s = "https://platform.claude.com/settings/keys"
        case .openai: s = "https://platform.openai.com/api-keys"
        case .gemini: s = "https://aistudio.google.com/apikey"
        case .nvidia: s = "https://build.nvidia.com/settings/api-keys"
        case .mistral: s = "https://console.mistral.ai/api-keys"
        case .groq: s = "https://console.groq.com/keys"
        case .deepseek: s = "https://platform.deepseek.com/api_keys"
        case .xai: s = "https://console.x.ai"
        case .openrouter: s = "https://openrouter.ai/settings/keys"
        case .local: s = "https://ollama.com/download"
        case .custom: return nil
        }
        return URL(string: s)
    }

    /// Un modèle local (ou un serveur maison) peut fonctionner sans clé.
    var needsKey: Bool { self != .local && self != .custom }

    /// Variable d'environnement lue si aucune clé n'est enregistrée.
    private var envVar: String? {
        switch self {
        case .openai: return "OPENAI_API_KEY"
        case .gemini: return "GEMINI_API_KEY"
        case .nvidia: return "NVIDIA_API_KEY"
        case .mistral: return "MISTRAL_API_KEY"
        case .groq: return "GROQ_API_KEY"
        case .deepseek: return "DEEPSEEK_API_KEY"
        case .xai: return "XAI_API_KEY"
        case .openrouter: return "OPENROUTER_API_KEY"
        default: return nil
        }
    }

    // MARK: Réglages

    static let prefKey = "provider"

    /// Fournisseur des questions.
    static var current: Provider {
        get { Provider(rawValue: UserDefaults.standard.string(forKey: prefKey) ?? "") ?? .anthropic }
        set { UserDefaults.standard.set(newValue.rawValue, forKey: prefKey) }
    }

    var modelKey: String { "providerModel.\(rawValue)" }
    var urlKey: String { "providerUrl.\(rawValue)" }

    var model: String {
        let m = (UserDefaults.standard.string(forKey: modelKey) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        return m.isEmpty ? defaultModel : m
    }

    var url: String {
        let u = (UserDefaults.standard.string(forKey: urlKey) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        var s = u.isEmpty ? defaultURL : u
        while s.hasSuffix("/") { s.removeLast() }
        return s
    }

    /// Nom affiché dans la bulle et l'historique.
    var modelLabel: String {
        let tail = model.split(separator: "/").last.map(String.init) ?? model
        return tail.isEmpty ? shortName : tail
    }

    private static var cache: [Provider: String] = [:]
    private var account: String { "api-key-\(rawValue)" }

    /// Clé du fournisseur (Trousseau, lue une fois par lancement), sinon sa variable d'environnement.
    var key: String? {
        if self == .anthropic { return Prefs.apiKey }
        if Self.cache[self] == nil { Self.cache[self] = Keychain.get(account) ?? "" }
        if let k = Self.cache[self], !k.isEmpty { return k }
        if let v = envVar, let k = ProcessInfo.processInfo.environment[v], !k.isEmpty { return k }
        return nil
    }

    func saveKey(_ value: String) {
        if self == .anthropic { Prefs.saveAPIKey(value); return }
        Keychain.set(value, account: account, label: "Intelligent Cursor — clé API \(shortName)")
        Self.cache[self] = value
    }

    /// Le fournisseur est prêt (clé présente, ou serveur sans clé).
    var isReady: Bool { key != nil || (!needsKey && !url.isEmpty) }

    static var hasCredentials: Bool { current.isReady }
}

/// Erreur d'un fournisseur compatible OpenAI.
struct ProviderError: LocalizedError {
    let message: String
    /// Le modèle ne lit pas les images : on peut réessayer sans la capture d'écran.
    var imagesRejected = false
    var errorDescription: String? { message }
}

/// Client minimal pour les API « compatibles OpenAI » (Chat Completions), en streaming (SSE).
enum CompatClient {
    struct Result {
        var text = ""
        var finishReason: String?
        var model: String?
    }

    static func stream(provider: Provider, key: String?, model: String, system: String,
                       messages: [[String: Any]],
                       onText: @escaping @MainActor (String) -> Void) async throws -> Result {
        try await RateLimiter.acquire()
        let base = provider.url
        guard !base.isEmpty, let endpoint = URL(string: "\(base)/chat/completions") else {
            throw ProviderError(message: "Indique l'adresse de l'API dans Réglages › Intelligence.")
        }
        let body: [String: Any] = [
            "model": model,
            "stream": true,
            "messages": [["role": "system", "content": system]] + messages,
        ]
        var req = URLRequest(url: endpoint)
        req.httpMethod = "POST"
        req.timeoutInterval = 300
        req.setValue("application/json", forHTTPHeaderField: "content-type")
        req.setValue("text/event-stream", forHTTPHeaderField: "accept")
        if let key, !key.isEmpty { req.setValue("Bearer \(key)", forHTTPHeaderField: "authorization") }
        if provider == .openrouter {
            req.setValue("Intelligent Cursor", forHTTPHeaderField: "X-Title")
            req.setValue("https://github.com/Roi-Crafteur/intelligent-cursor", forHTTPHeaderField: "HTTP-Referer")
        }
        req.httpBody = try JSONSerialization.data(withJSONObject: body)

        let bytes: URLSession.AsyncBytes
        let response: URLResponse
        do {
            (bytes, response) = try await URLSession.shared.bytes(for: req)
        } catch let e as URLError where provider == .local && e.code != .cancelled {
            throw ProviderError(message: "Serveur local injoignable (\(base)). Lance Ollama ou LM Studio, ou corrige l'adresse dans Réglages › Intelligence.")
        }
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        log.debug("API \(provider.shortName) : \(model) → HTTP \(status)")
        if status != 200 {
            var raw = ""
            for try await line in bytes.lines { raw += line }
            log.error("API \(provider.shortName) : HTTP \(status) — \(String(raw.prefix(300)))")
            throw describe(provider, status: status, raw: raw)
        }

        var result = Result()
        for try await line in bytes.lines {
            try Task.checkCancellation()
            guard line.hasPrefix("data:") else { continue }
            let payload = line.dropFirst(5).trimmingCharacters(in: .whitespaces)
            if payload == "[DONE]" { break }
            guard let data = payload.data(using: .utf8),
                  let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { continue }
            if let err = json["error"] as? [String: Any] {
                throw ProviderError(message: "Erreur \(provider.shortName) : \(err["message"] as? String ?? "\(err)")")
            }
            if result.model == nil { result.model = json["model"] as? String }
            guard let choice = (json["choices"] as? [[String: Any]])?.first else { continue }
            if let fr = choice["finish_reason"] as? String { result.finishReason = fr }
            if let text = (choice["delta"] as? [String: Any])?["content"] as? String, !text.isEmpty {
                result.text += text
                await onText(text)
            }
        }
        return result
    }

    private static func describe(_ p: Provider, status: Int, raw: String) -> ProviderError {
        var detail = raw
        if let data = raw.data(using: .utf8), let any = try? JSONSerialization.jsonObject(with: data) {
            let obj = (any as? [String: Any]) ?? (any as? [[String: Any]])?.first
            let err = obj?["error"] as? [String: Any]
            detail = (err?["message"] as? String) ?? (obj?["message"] as? String) ?? (obj?["detail"] as? String) ?? raw
        }
        if detail.count > 300 { detail = String(detail.prefix(300)) + "…" }
        let lower = detail.lowercased()
        let images = [400, 404, 415, 422, 500].contains(status)
            && ["image", "vision", "multimodal", "multi-modal", "image_url", "content must be a string", "unsupported content"]
                .contains { lower.contains($0) }
        let name = p.shortName
        let message: String
        switch status {
        case 401, 403: message = "Clé \(name) refusée. Vérifie-la dans Réglages › Intelligence."
        case 404 where !images: message = "Modèle ou adresse introuvable chez \(name) (\(detail)). Choisis un autre modèle dans Réglages › Intelligence."
        case 429: message = "Limite de requêtes \(name) atteinte (ou crédit épuisé). Réessaie dans un instant."
        case 500... where !images: message = "\(name) est indisponible pour le moment (\(status)). Réessaie dans un instant."
        default: message = "Erreur \(name) (\(status)) : \(detail)"
        }
        return ProviderError(message: message, imagesRejected: images)
    }

    /// Modèles proposés par le fournisseur (GET /models).
    static func listModels(provider: Provider, key: String?) async throws -> [String] {
        let base = provider.url
        guard !base.isEmpty, let endpoint = URL(string: "\(base)/models") else {
            throw ProviderError(message: "Indique d'abord l'adresse de l'API.")
        }
        var req = URLRequest(url: endpoint)
        req.timeoutInterval = 20
        if let key, !key.isEmpty { req.setValue("Bearer \(key)", forHTTPHeaderField: "authorization") }
        let (data, response) = try await URLSession.shared.data(for: req)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else {
            throw describe(provider, status: status, raw: String(data: data, encoding: .utf8) ?? "")
        }
        let any = try JSONSerialization.jsonObject(with: data)
        let obj = any as? [String: Any]
        let items = (obj?["data"] as? [[String: Any]]) ?? (obj?["models"] as? [[String: Any]]) ?? (any as? [[String: Any]]) ?? []
        let ids = items.compactMap { ($0["id"] as? String) ?? ($0["name"] as? String) }
            .map { $0.hasPrefix("models/") ? String($0.dropFirst(7)) : $0 }
            .filter { !$0.isEmpty }
        return Array(Set(ids)).sorted { $0.localizedCaseInsensitiveCompare($1) == .orderedAscending }
    }
}
