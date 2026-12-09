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
    static let rateLimitPerMinute = "rateLimitPerMinute"     // nombre d'appels autorisés par période
    static let rateLimitPeriod = "rateLimitPeriod"
    static let rateLimitUnit = "rateLimitUnit"
    static let rateLimitMinGap = "rateLimitMinGap"
    static let discreetVisibility = "discreetVisibility"
    static let silentEnabled = "silentEnabled"
    static let verboseLog = "verboseLog"
    static let silentQuestion = "silentQuestion"
    static let silentDelivery = "silentDelivery"
    static let silentTypingSpeed = "silentTypingSpeed"
    static let silentHighlightStyle = "silentHighlightStyle"
    static let silentNoteFont = "silentNoteFont"
    static let silentNoteStrength = "silentNoteStrength"
}

/// Question silencieuse : ce qui arrive à la réponse (aucune bulle ne s'ouvre).
enum SilentDelivery: Int, CaseIterable, Identifiable {
    case hover = 0, typeOnClick = 1, copy = 2, agent = 3, highlight = 4, annotate = 5
    var id: Int { rawValue }
    /// Ordre d'affichage dans les réglages.
    static var allCases: [SilentDelivery] { [.hover, .highlight, .annotate, .typeOnClick, .copy, .agent] }
    var label: String {
        switch self {
        case .hover: return "Survol"
        case .highlight: return "Surbrillance"
        case .annotate: return "Écrire à l'écran"
        case .typeOnClick: return "Écrire au clic"
        case .copy: return "Copier"
        case .agent: return "Agent auto"
        }
    }
    var detail: String {
        switch self {
        case .hover: return "Un petit point apparaît près du curseur. Passe la souris dessus pour lire la réponse ; clique dessus pour la copier."
        case .annotate: return "Les réponses s'écrivent directement sur ton écran, lettre par lettre, à leur place : dans chaque case vide d'un tableau, chaque blanc, à côté de chaque question. Rien n'est tapé dans la page ; invisible des captures et partages d'écran. Échap efface tout (sinon au bout de 10 min)."
        case .highlight: return "La bonne réponse est très légèrement surlignée à l'écran (option, case, mot…). Le surlignage s'efface au premier clic, avec Échap ou au bout de 3 min. Si la réponse n'apparaît pas à l'écran, c'est le point au survol qui prend le relais."
        case .typeOnClick: return "Quand la réponse est prête, clique dans un champ : elle s'y écrit toute seule, lettre par lettre, à la vitesse d'une personne. Échap arrête la frappe."
        case .copy: return "La réponse est copiée dans le presse-papiers, sans rien afficher d'autre qu'un point qui s'éteint."
        case .agent: return "L'agent fait lui-même ce que demande l'écran (écrire, cocher, sélectionner), sans validation et sans rien envoyer à la fin. Fonctionne avec Claude. Échap l'arrête."
        }
    }
}

/// Unité de la période de la limite d'appels.
enum RateUnit: Int, CaseIterable, Identifiable {
    case second = 0, minute, hour
    var id: Int { rawValue }
    var seconds: TimeInterval { [1, 60, 3600][rawValue] }
    func label(_ n: Int) -> String {
        switch self {
        case .second: return n > 1 ? "secondes" : "seconde"
        case .minute: return n > 1 ? "minutes" : "minute"
        case .hour: return n > 1 ? "heures" : "heure"
        }
    }
}

/// Indicateur de la surbrillance (question silencieuse).
enum HighlightStyle: Int, CaseIterable, Identifiable {
    case veil = 0, underline, dot
    var id: Int { rawValue }
    var label: String {
        switch self {
        case .veil: return "Voile"
        case .underline: return "Soulignement"
        case .dot: return "Point"
        }
    }
    var detail: String {
        switch self {
        case .veil: return "Un voile à peine teinté sur la bonne réponse, sans contour."
        case .underline: return "Un trait très fin sous la bonne réponse."
        case .dot: return "Un point minuscule juste à gauche de la bonne réponse."
        }
    }
}

/// Vitesse de frappe « humaine » de la question silencieuse.
enum TypingSpeed: Int, CaseIterable, Identifiable {
    case slow = 0, normal, fast
    var id: Int { rawValue }
    var label: String {
        switch self {
        case .slow: return "Lente"
        case .normal: return "Normale"
        case .fast: return "Rapide"
        }
    }
    /// Délai moyen entre deux caractères, en millisecondes.
    var meanDelay: Double {
        switch self {
        case .slow: return 210
        case .normal: return 120
        case .fast: return 65
        }
    }
}

/// Visibilité de la bulle en mode discret (uniquement en mode discret).
enum DiscreetVisibility: Int, CaseIterable, Identifiable {
    case invisible = 0, semiInvisible, semiVisible, visible
    var id: Int { rawValue }
    var label: String {
        switch self {
        case .invisible: return "Invisible"
        case .semiInvisible: return "Semi-invisible"
        case .semiVisible: return "Semi-visible"
        case .visible: return "Visible"
        }
    }
    var detail: String {
        switch self {
        case .invisible: return "Aucun fond : seulement le texte, avec un léger halo pour rester lisible."
        case .semiInvisible: return "Un voile à peine perceptible derrière le texte."
        case .semiVisible: return "Verre clair qui prend la couleur de ce qu'il y a dessous."
        case .visible: return "Verre dépoli, comme hors du mode discret, sans ombre."
        }
    }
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
            PrefKey.rateLimitPeriod: 1,
            PrefKey.rateLimitUnit: RateUnit.minute.rawValue,
            PrefKey.rateLimitMinGap: 0,
            PrefKey.discreetVisibility: DiscreetVisibility.semiVisible.rawValue,
            PrefKey.silentEnabled: false,
            PrefKey.verboseLog: false,
            PrefKey.silentQuestion: "",
            PrefKey.silentDelivery: SilentDelivery.hover.rawValue,
            PrefKey.silentTypingSpeed: TypingSpeed.normal.rawValue,
            PrefKey.silentHighlightStyle: HighlightStyle.veil.rawValue,
            PrefKey.silentNoteFont: 0,
            PrefKey.silentNoteStrength: 1,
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
    static var discreetVisibility: DiscreetVisibility {
        DiscreetVisibility(rawValue: d.integer(forKey: PrefKey.discreetVisibility)) ?? .semiVisible
    }
    /// Question silencieuse (désactivée par défaut).
    static var silentEnabled: Bool { d.bool(forKey: PrefKey.silentEnabled) }
    static var verboseLog: Bool { d.bool(forKey: PrefKey.verboseLog) }
    static let silentDefaultQuestion = "Réponds à la question visible à l'écran (sous ou près du curseur)."
    static var silentQuestion: String {
        let q = (d.string(forKey: PrefKey.silentQuestion) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        return q.isEmpty ? silentDefaultQuestion : q
    }
    static var silentDelivery: SilentDelivery { SilentDelivery(rawValue: d.integer(forKey: PrefKey.silentDelivery)) ?? .hover }
    /// Écrire à l'écran : 0 manuscrite, 1 normale ; intensité 0 pâle, 1 normale, 2 forte.
    static var silentNoteHandwritten: Bool { d.integer(forKey: PrefKey.silentNoteFont) == 0 }
    static var silentNoteStrength: Int { max(0, min(d.integer(forKey: PrefKey.silentNoteStrength), 2)) }
    static var silentHighlightStyle: HighlightStyle {
        HighlightStyle(rawValue: d.integer(forKey: PrefKey.silentHighlightStyle)) ?? .veil
    }
    static var silentTypingSpeed: TypingSpeed { TypingSpeed(rawValue: d.integer(forKey: PrefKey.silentTypingSpeed)) ?? .normal }
    /// Limite d'appels à l'API par minute (désactivée par défaut).
    static var rateLimitEnabled: Bool { d.bool(forKey: PrefKey.rateLimitEnabled) }
    /// Nombre d'appels autorisés par période.
    static var rateLimitCount: Int { max(1, min(d.integer(forKey: PrefKey.rateLimitPerMinute), 10_000)) }
    static var rateLimitPeriod: Int { max(1, min(d.integer(forKey: PrefKey.rateLimitPeriod), 999)) }
    static var rateLimitUnit: RateUnit { RateUnit(rawValue: d.integer(forKey: PrefKey.rateLimitUnit)) ?? .minute }
    /// Durée de la période, en secondes.
    static var rateLimitWindow: TimeInterval { TimeInterval(rateLimitPeriod) * rateLimitUnit.seconds }
    /// Écart minimal entre deux appels, en secondes (0 = aucun).
    static var rateLimitMinGap: Int { max(0, min(d.integer(forKey: PrefKey.rateLimitMinGap), 3600)) }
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
