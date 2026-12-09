import Foundation
import Security

/// Clés UserDefaults partagées entre le code et la fenêtre de réglages (@AppStorage).
enum PrefKey {
    static let model = "model"
    static let effort = "effort"
    static let language = "language"
    static let speakAnswers = "speakAnswers"
    static let shortcut = "shortcut"
    static let videoMode = "videoMode"
    static let pointing = "pointing"
    static let customInstructions = "customInstructions"
    static let discreet = "discreet"
    static let privateMode = "privateMode"
    static let agentMode = "agentMode"
    static let agentConfirm = "agentConfirm"
    static let webSearch = "webSearch"
    static let clickThrough = "clickThrough"
    static let updateRepo = "updateRepo"
    static let autoUpdate = "autoUpdate"
    static let humanize = "humanize"
    static let autoSendSelection = "autoSendSelection"
    static let attachFinderSelection = "attachFinderSelection"
    static let agentModel = "agentModel"
    static let agentFast = "agentFast"
    static let bindings = "bindings"
    static let historyContextDays = "historyContextDays"
    static let rateLimitEnabled = "rateLimitEnabled"
    static let rateLimitPerMinute = "rateLimitPerMinute"
}

enum ModelChoice: String, CaseIterable, Identifiable {
    case opus = "claude-opus-5-5"
    case sonnet = "claude-sonnet-5-5"
    case haiku = "claude-haiku-5-5"

    var id: String { rawValue }

    var label: String {
        switch self {
        case .opus: return "Claude Opus 5.5 — le plus intelligent"
        case .sonnet: return "Claude Sonnet 5.5 — équilibré"
        case .haiku: return "Claude Haiku 5.5 — le plus rapide"
        }
    }

    var shortName: String {
        switch self {
        case .opus: return "Opus 5.5"
        case .sonnet: return "Sonnet 5.5"
        case .haiku: return "Haiku 5.5"
        }
    }
}

enum Prefs {
    private static var d: UserDefaults { .standard }

    static func registerDefaults() {
        d.register(defaults: [
            PrefKey.model: ModelChoice.opus.rawValue,
            PrefKey.effort: "low",
            PrefKey.language: "fr-FR",
            PrefKey.speakAnswers: false,
            PrefKey.videoMode: true,
            PrefKey.pointing: true,
            PrefKey.discreet: false,
            PrefKey.privateMode: false,
            PrefKey.agentMode: false,
            PrefKey.agentConfirm: true,
            PrefKey.webSearch: true,
            PrefKey.clickThrough: true,
            PrefKey.updateRepo: "Roi-Crafteur/intelligent-cursor",
            PrefKey.autoUpdate: true,
            PrefKey.humanize: false,
            PrefKey.autoSendSelection: true,
            PrefKey.attachFinderSelection: true,
            PrefKey.agentModel: ModelChoice.opus.rawValue,
            PrefKey.agentFast: true,
            PrefKey.historyContextDays: 5,
            PrefKey.rateLimitEnabled: false,
            PrefKey.rateLimitPerMinute: 10,
        ])
    }

    static var model: ModelChoice { ModelChoice(rawValue: d.string(forKey: PrefKey.model) ?? "") ?? .opus }
    /// Modèle du mode Agent (distinct : un petit modèle s'arrête souvent trop tôt sur les tâches longues).
    static var agentModel: ModelChoice { ModelChoice(rawValue: d.string(forKey: PrefKey.agentModel) ?? "") ?? .opus }
    /// Mode rapide d'Opus 5.5 pour l'agent : sortie jusqu'à 2,5× plus rapide, prix doublé.
    static var agentFast: Bool { d.bool(forKey: PrefKey.agentFast) }
    static var effort: String { d.string(forKey: PrefKey.effort) ?? "low" }
    static var language: String { d.string(forKey: PrefKey.language) ?? "fr-FR" }
    static var speakAnswers: Bool { d.bool(forKey: PrefKey.speakAnswers) }
    static var videoMode: Bool { d.bool(forKey: PrefKey.videoMode) }
    static var pointing: Bool { d.bool(forKey: PrefKey.pointing) }
    static var customInstructions: String { d.string(forKey: PrefKey.customInstructions) ?? "" }
    static var discreet: Bool {
        get { d.bool(forKey: PrefKey.discreet) }
        set { d.set(newValue, forKey: PrefKey.discreet) }
    }
    static var privateMode: Bool {
        get { d.bool(forKey: PrefKey.privateMode) }
        set { d.set(newValue, forKey: PrefKey.privateMode) }
    }
    static var agentMode: Bool {
        get { d.bool(forKey: PrefKey.agentMode) }
        set { d.set(newValue, forKey: PrefKey.agentMode) }
    }
    /// Claude peut chercher sur le web et interroger des API publiques gratuites.
    static var webSearch: Bool { d.bool(forKey: PrefKey.webSearch) }
    /// La bulle laisse passer la souris (la page dessous ne voit jamais le curseur « sortir ») ; ⌥ pour cliquer.
    static var clickThrough: Bool { d.bool(forKey: PrefKey.clickThrough) }
    /// Dépôt GitHub « propriétaire/nom » dont les Releases fournissent les mises à jour.
    static var updateRepo: String { (d.string(forKey: PrefKey.updateRepo) ?? "").trimmingCharacters(in: .whitespaces) }
    static var autoUpdate: Bool { d.bool(forKey: PrefKey.autoUpdate) }
    /// Texte surligné au déclenchement → envoyé tout de suite à Claude.
    static var autoSendSelection: Bool { d.bool(forKey: PrefKey.autoSendSelection) }
    /// Fichiers / dossiers sélectionnés dans le Finder au déclenchement → joints à la question.
    static var attachFinderSelection: Bool { d.bool(forKey: PrefKey.attachFinderSelection) }
    /// Style « Humanize » : réponses courtes, naturelles, un peu approximatives.
    static var humanize: Bool {
        get { d.bool(forKey: PrefKey.humanize) }
        set { d.set(newValue, forKey: PrefKey.humanize) }
    }
    /// Nombre de jours d'historique que Claude peut relire ou reprendre (0 = jamais).
    static var historyContextDays: Int { max(0, min(d.integer(forKey: PrefKey.historyContextDays), 90)) }
    /// Limite d'appels à l'API par minute (désactivée par défaut).
    static var rateLimitEnabled: Bool { d.bool(forKey: PrefKey.rateLimitEnabled) }
    static var rateLimitPerMinute: Int { max(1, min(d.integer(forKey: PrefKey.rateLimitPerMinute), 600)) }
    /// false = l'agent agit automatiquement, sans demander.
    static var agentConfirm: Bool {
        get { d.bool(forKey: PrefKey.agentConfirm) }
        set { d.set(newValue, forKey: PrefKey.agentConfirm) }
    }

    /// Clé API : Trousseau (lu une seule fois par lancement), puis variable d'environnement ANTHROPIC_API_KEY.
    static var apiKey: String? {
        if cachedKey == nil { cachedKey = Keychain.get(Keychain.apiKeyAccount) ?? "" }
        if let k = cachedKey, !k.isEmpty { return k }
        if let k = ProcessInfo.processInfo.environment["ANTHROPIC_API_KEY"], !k.isEmpty { return k }
        return nil
    }

    static func saveAPIKey(_ key: String) {
        Keychain.set(key, account: Keychain.apiKeyAccount)
        cachedKey = key
    }

    private static var cachedKey: String?
}

/// Stockage minimal de la clé API dans le Trousseau macOS.
enum Keychain {
    private static let service = "app.intelligentcursor.mac"
    /// Nouvelle entrée, créée par l'app signée de façon stable : macOS ne demande plus de mot de passe.
    /// (L'ancienne entrée « anthropic-api-key » appartenait aux anciennes versions et n'est plus lue.)
    static let apiKeyAccount = "api-key"

    /// Lecture sans jamais afficher de demande de mot de passe : si l'accès est refusé, on renvoie nil.
    static func get(_ account: String) -> String? {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var out: AnyObject?
        let status = withoutUserInteraction { SecItemCopyMatching(query as CFDictionary, &out) }
        guard status == errSecSuccess, let data = out as? Data else {
            if status != errSecItemNotFound { log.error("Trousseau : lecture impossible (\(status, privacy: .public))") }
            return nil
        }
        return String(data: data, encoding: .utf8)
    }

    static func set(_ value: String, account: String, label: String = "Intelligent Cursor — clé API Anthropic") {
        let base: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
        _ = withoutUserInteraction { SecItemDelete(base as CFDictionary) }
        guard !value.isEmpty else { return }
        var add = base
        add[kSecValueData as String] = Data(value.utf8)
        add[kSecAttrLabel as String] = label
        let status = SecItemAdd(add as CFDictionary, nil)
        if status != errSecSuccess { log.error("Trousseau : écriture impossible (\(status, privacy: .public))") }
    }

    private static func withoutUserInteraction(_ body: () -> OSStatus) -> OSStatus {
        SecKeychainSetUserInteractionAllowed(false)
        defer { SecKeychainSetUserInteractionAllowed(true) }
        return body()
    }
}
