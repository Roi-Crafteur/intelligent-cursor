import Foundation

/// Client HTTP minimal pour l'API Messages d'Anthropic, en streaming (SSE).
/// Swift n'a pas de SDK officiel : on parle directement à POST /v1/messages.
struct ClaudeClient {
    struct Result {
        /// Blocs de contenu de la réponse, tels quels, pour les renvoyer dans l'historique.
        var content: [[String: Any]]
        var stopReason: String?
        var model: String?
        /// Identifiant de la réponse (sert à continuer un fil de messages).
        var id: String?
        /// Conteneur utilisé par les outils serveur (filtrage dynamique de la recherche web) : à renvoyer après pause_turn.
        var container: String?
    }

    enum ClientError: LocalizedError {
        case http(Int, String, code: String? = nil)
        case stream(String)

        /// `error.details.error_code` renvoyé par l'API (erreurs de fil de messages, etc.).
        var code: String? { if case .http(_, _, let c) = self { return c }; return nil }

        var errorDescription: String? {
            switch self {
            case .http(401, _, _): return "Clé API invalide. Ouvre les réglages pour la corriger."
            case .http(429, _, _): return "Limite de requêtes atteinte. Réessaie dans un instant."
            case .http(529, _, _): return "L'API est surchargée. Réessaie dans un instant."
            case .http(let code, let msg, _): return "Erreur API (\(code)) : \(msg)"
            case .stream(let msg): return "Erreur pendant la réponse : \(msg)"
            }
        }
    }

    private static let endpoint = URL(string: "https://api.anthropic.com/v1/messages")!

    func stream(apiKey: String,
                model: ModelChoice,
                effort: String,
                system: String,
                messages: [[String: Any]],
                tools: [[String: Any]]? = nil,
                container: String? = nil,
                thread: [String: Any]? = nil,
                speed: String? = nil,
                onBlockStart: (@MainActor ([String: Any]) -> Void)? = nil,
                onText: @escaping @MainActor (String) -> Void) async throws -> Result {
        try await RateLimiter.acquire()
        // Fil de messages : une requête « continue » n'envoie que les nouveaux messages, sans system ni tools.
        let continuing = (thread?["type"] as? String) == "continue"
        var body: [String: Any] = [
            "model": model.rawValue,
            "max_tokens": 16000,
            "stream": true,
            "messages": messages,
            // Mise en cache automatique du préfixe : les questions de suivi coûtent bien moins cher.
            "cache_control": ["type": "ephemeral"],
            "output_config": ["effort": effort],
        ]

        if !continuing {
            body["system"] = system
            if let tools { body["tools"] = tools }
        }
        if let container { body["container"] = container }
        if let thread { body["thread"] = thread }
        if let speed { body["speed"] = speed }
        var betas: [String] = []
        if thread != nil { betas.append("message-threads-2026-08-12") }

        var req = URLRequest(url: Self.endpoint)
        req.httpMethod = "POST"
        req.timeoutInterval = 300
        req.setValue("application/json", forHTTPHeaderField: "content-type")
        req.setValue(apiKey, forHTTPHeaderField: "x-api-key")
        req.setValue("2026-10-21", forHTTPHeaderField: "anthropic-version")
        if model != .haiku {
            // Si le modèle refuse une requête par excès de prudence, l'API relance sur un modèle de repli.
            betas.append("server-side-fallback-2026-07-01")
            body["fallbacks"] = "default"
        }
        if !betas.isEmpty { req.setValue(betas.joined(separator: ","), forHTTPHeaderField: "anthropic-beta") }
        req.httpBody = try JSONSerialization.data(withJSONObject: body)

        let sent = Date()
        log.debug("API Claude : requête \(model.rawValue) (effort \(effort)\(speed != nil ? ", rapide" : ""), \(messages.count) message(s), \(req.httpBody?.count ?? 0) octets)")
        let (bytes, response) = try await URLSession.shared.bytes(for: req)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        log.debug("API Claude : HTTP \(status) en \(String(format: "%.1f", Date().timeIntervalSince(sent))) s")
        if status != 200 {
            var raw = ""
            for try await line in bytes.lines { raw += line }
            log.error("API Claude : HTTP \(status) — \(Self.errorInfo(raw).0 ?? String(raw.prefix(300)))")
            // Mode rapide saturé (il a sa propre limite) : on refait la requête à vitesse normale.
            if status == 429, speed != nil {
                log.notice("Mode rapide saturé → vitesse normale")
                return try await stream(apiKey: apiKey, model: model, effort: effort, system: system, messages: messages,
                                        tools: tools, container: container, thread: thread, speed: nil,
                                        onBlockStart: onBlockStart, onText: onText)
            }
            let (message, code) = Self.errorInfo(raw)
            throw ClientError.http(status, message ?? raw, code: code)
        }

        var blocks: [Int: [String: Any]] = [:]
        var result = Result(content: [], stopReason: nil, model: nil, id: nil, container: container)

        for try await line in bytes.lines {
            try Task.checkCancellation()
            guard line.hasPrefix("data:") else { continue }
            let payload = line.dropFirst(5).trimmingCharacters(in: .whitespaces)
            guard let data = payload.data(using: .utf8),
                  let event = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let type = event["type"] as? String else { continue }

            switch type {
            case "message_start":
                let message = event["message"] as? [String: Any]
                result.model = message?["model"] as? String
                result.id = message?["id"] as? String
                if let c = Self.containerID(message?["container"]) { result.container = c }
            case "content_block_start":
                if let i = event["index"] as? Int, let block = event["content_block"] as? [String: Any] {
                    blocks[i] = block
                    if let onBlockStart { await onBlockStart(block) }
                }
            case "content_block_delta":
                guard let i = event["index"] as? Int, let delta = event["delta"] as? [String: Any],
                      var block = blocks[i] else { continue }
                switch delta["type"] as? String {
                case "text_delta":
                    let t = delta["text"] as? String ?? ""
                    block["text"] = (block["text"] as? String ?? "") + t
                    await onText(t)
                case "thinking_delta":
                    block["thinking"] = (block["thinking"] as? String ?? "") + (delta["thinking"] as? String ?? "")
                case "input_json_delta":
                    block["_json"] = (block["_json"] as? String ?? "") + (delta["partial_json"] as? String ?? "")
                case "citations_delta":
                    if let c = delta["citation"] { block["citations"] = (block["citations"] as? [Any] ?? []) + [c] }
                case "signature_delta":
                    block["signature"] = (block["signature"] as? String ?? "") + (delta["signature"] as? String ?? "")
                default:
                    break
                }
                blocks[i] = block
            case "content_block_stop":
                // Entrée d'un appel d'outil : JSON reçu par morceaux, analysé à la fin du bloc.
                if let i = event["index"] as? Int, var block = blocks[i], let json = block["_json"] as? String {
                    block.removeValue(forKey: "_json")
                    let parsed = json.isEmpty ? [:] :
                        (try? JSONSerialization.jsonObject(with: Data(json.utf8))) as? [String: Any]
                    block["input"] = parsed ?? [:]
                    if parsed == nil { block["_invalid"] = true }
                    blocks[i] = block
                }
            case "message_delta":
                if let d = event["delta"] as? [String: Any] {
                    if let r = d["stop_reason"] as? String { result.stopReason = r }
                    if let c = Self.containerID(d["container"]) { result.container = c }
                }
            case "error":
                let msg = (event["error"] as? [String: Any])?["message"] as? String ?? "inconnue"
                throw ClientError.stream(msg)
            default:
                break
            }
        }

        result.content = blocks.keys.sorted().compactMap { blocks[$0] }
        return result
    }

    private static func containerID(_ v: Any?) -> String? {
        if let s = v as? String { return s }
        return (v as? [String: Any])?["id"] as? String
    }

    private static func errorInfo(_ raw: String) -> (String?, String?) {
        guard let data = raw.data(using: .utf8),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let err = json["error"] as? [String: Any] else { return (nil, nil) }
        let code = (err["details"] as? [String: Any])?["error_code"] as? String
        return (err["message"] as? String, code)
    }

    /// Ouvre la connexion HTTPS à l'avance (TLS + HTTP/2) pendant que l'utilisateur parle ou écrit :
    /// la vraie requête part ensuite sur une connexion déjà prête.
    @MainActor private static var lastWarmUp = Date.distantPast
    @MainActor static func warmUp() {
        guard Date().timeIntervalSince(lastWarmUp) > 20 else { return }
        lastWarmUp = Date()
        var req = URLRequest(url: URL(string: "https://api.anthropic.com/")!, timeoutInterval: 5)
        req.httpMethod = "HEAD"
        URLSession.shared.dataTask(with: req).resume()
    }
}
