import Foundation

/// Conversations passées (historique local) : Claude peut les relire à la demande (outil `past_conversations`,
/// ou contexte joint pour les autres fournisseurs), et l'utilisateur peut en reprendre une depuis l'Historique.
/// Limité aux N derniers jours (Réglages › Général, 5 par défaut) ; rien en mode privé.
@MainActor
enum PastConversations {
    static let toolName = "past_conversations"

    static var days: Int { Prefs.historyContextDays }
    static var enabled: Bool { days > 0 && !Prefs.privateMode }

    private static var cutoff: Date { Date().addingTimeInterval(-Double(days) * 86_400) }

    /// L'entrée est-elle assez récente pour être relue ou reprise ?
    static func isRecent(_ e: HistoryEntry) -> Bool { days > 0 && e.date >= cutoff }

    /// Outil « client » (exécuté ici) proposé à Claude.
    static var definition: [String: Any] {
        [
            "name": toolName,
            "description": """
            Read the user's previous conversations with you, from this app's local history (last \(days) \
            day\(days > 1 ? "s" : "")): their questions or agent tasks, and your answers or task summaries, \
            grouped by conversation, most recent first. Call it when the user refers to an earlier \
            conversation or something done before that is not in the current conversation ("the previous \
            discussion", "what you did earlier", "like last time", "yesterday", "la discussion précédente", \
            "ce que tu as fait tout à l'heure"…). Don't call it otherwise.
            """,
            "input_schema": [
                "type": "object",
                "properties": [
                    "query": ["type": "string",
                              "description": "Keywords to look for, or an empty string for the most recent conversations."],
                ],
                "required": ["query"],
                "additionalProperties": false,
            ] as [String: Any],
            "strict": true,
        ]
    }

    /// Exécute l'outil.
    static func run(_ input: [String: Any], excluding current: UUID?) -> String {
        guard enabled else { return "Past conversations are disabled by the user." }
        return digest(query: input["query"] as? String ?? "", excluding: current)
    }

    /// Libellé affiché dans la bulle pendant la lecture.
    static let activity = "Relit tes conversations passées…"

    /// Texte lisible par Claude : conversations récentes (filtrées par mots-clés si `query` n'est pas vide).
    static func digest(query: String, excluding current: UUID?, maxChars: Int = 18_000) -> String {
        let recent = HistoryStore.shared.entries.filter { isRecent($0) && ($0.conversation == nil || $0.conversation != current) }
        guard !recent.isEmpty else {
            return "No past conversation in the last \(days) day\(days > 1 ? "s" : "") (the history is empty or private mode was on)."
        }
        let words = query.lowercased().folding(options: .diacriticInsensitive, locale: nil)
            .split(whereSeparator: { !$0.isLetter && !$0.isNumber }).map(String.init).filter { $0.count >= 3 }
        var picked = recent
        var header = "Past conversations from the last \(days) day\(days > 1 ? "s" : "") (most recent first):"
        if !words.isEmpty {
            let matching = recent.filter { e in
                let hay = (e.question + " " + e.answer).lowercased().folding(options: .diacriticInsensitive, locale: nil)
                return words.contains { hay.contains($0) }
            }
            if matching.isEmpty {
                header = "Nothing matches \"\(query)\". " + header
            } else {
                // Conversations entières dès qu'un de leurs échanges correspond.
                let ids = Set(matching.map(key))
                picked = recent.filter { ids.contains(key($0)) }
            }
        }
        // Regroupe par conversation, dans l'ordre de la plus récente.
        var order: [String] = []
        var groups: [String: [HistoryEntry]] = [:]
        for e in picked {
            let k = key(e)
            if groups[k] == nil { order.append(k) }
            groups[k, default: []].append(e)
        }
        var out = header
        var count = 0
        for k in order {
            let items = groups[k]!.reversed()       // chronologique
            guard let first = items.first else { continue }
            let block = "\n\n## Conversation of \(first.date.formatted(.dateTime.weekday(.wide).day().month(.wide).hour().minute()))\n"
                + transcript(Array(items))
            if out.count + block.count > maxChars {
                if count == 0 { out += String(block.prefix(maxChars - out.count)) + "…" }
                out += "\n\n[Older conversations omitted.]"
                break
            }
            out += block
            count += 1
        }
        return out
    }

    /// Échanges, un par paragraphe (ordre chronologique).
    static func transcript(_ items: [HistoryEntry]) -> String {
        items.map { e in
            "[\(e.date.formatted(.dateTime.hour().minute()))] " + (e.kind == .agent ? "User's agent task: " : "User: ") + clip(e.question, 1_200)
                + "\n" + (e.kind == .agent ? "Agent result: " : "Assistant: ") + clip(e.answer.isEmpty ? "(no answer)" : e.answer, 2_500)
        }.joined(separator: "\n")
    }

    /// Les échanges de la conversation d'une entrée, du plus ancien au plus récent.
    static func exchanges(of entry: HistoryEntry) -> [HistoryEntry] {
        guard let c = entry.conversation else { return [entry] }
        return HistoryStore.shared.entries.filter { $0.conversation == c }.reversed()
    }

    /// La question fait-elle référence à une conversation passée ? (pour les fournisseurs sans outils)
    static func mentionsPast(_ question: String) -> Bool {
        let q = question.lowercased().replacingOccurrences(of: "’", with: "'")
        return q.range(of: pastPattern, options: .regularExpression) != nil
    }

    private static let pastPattern =
        #"(discussion|conversation|échange|echange|session|question|tâche|tache|demande)s? (précédente?s?|precedente?s?|d'avant|d'hier|passée?s?|dernière|derniere)"#
        + #"|(dernière|derniere|précédente|precedente) (discussion|conversation|fois|session)"#
        + #"|tout à l'heure|tout a l'heure|l'autre jour|avant-hier|\bhier\b|précédemment|precedemment"#
        + #"|ce (que tu as|qu'on a|que tu m'as|que j'ai) (fait|dit|vu|écrit|ecrit|demandé|demande|répondu|repondu|trouvé|trouve)"#
        + #"|tu m'as (dit|répondu|repondu|expliqué|explique|donné|donne|montré|montre)|on (en )?a (parlé|parle|vu|fait)"#
        + #"|\bprevious(ly)? (conversation|chat|discussion|session|answer|task)|last time|earlier today|\byesterday\b"#
        + #"|what (you|we) (did|said|discussed|found)|you (told|showed) me"#

    private static func key(_ e: HistoryEntry) -> String { (e.conversation ?? e.id).uuidString }

    private static func clip(_ s: String, _ max: Int) -> String {
        s.count > max ? String(s.prefix(max)) + "…" : s
    }
}
