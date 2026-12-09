import AppKit

/// Quand une commande est active.
enum CommandScope: Hashable, Sendable {
    case answer     // une réponse est affichée
    case bubble     // la bulle est visible
    case approval   // l'agent attend ta validation
    case agent      // une tâche de l'agent est en cours, en pause, ou peut être relancée
    case silent     // la question silencieuse est activée dans les réglages
    case global     // partout
}

/// Toutes les actions configurables (Réglages › Commandes).
enum Command: String, CaseIterable, Identifiable, Codable, Sendable {
    // Réponse
    case copyAnswer, insertAnswer, newConversation, closeBubble
    // Agent
    case approveAction, pauseAgent, stopAgent
    // Actions rapides (texte surligné, sinon ce qui est sous le curseur)
    case quickTranslate, quickSummarize, quickExplain, quickCorrect, quickHumanize
    // Question silencieuse
    case silentAsk
    // Ouvrir
    case openBar, openHistory, openSettings
    // Modes
    case toggleHumanize, toggleDiscreet, togglePrivate, toggleAgentMode

    var id: String { rawValue }

    enum Group: String, CaseIterable, Identifiable {
        case answer = "Réponse affichée"
        case agent = "Mode Agent"
        case quick = "Actions rapides"
        case silent = "Question silencieuse"
        case open = "Ouvrir"
        case modes = "Modes"
        var id: String { rawValue }
        var footer: String {
            switch self {
            case .answer: return "Actifs seulement quand une réponse est affichée (Fermer : dès que la bulle est visible ; arrête aussi l'agent)."
            case .agent: return "Autoriser : quand l'agent attend ta validation. Pause / reprise : pendant une tâche (en pause, écris une précision dans la bulle avant de reprendre) ; après une tâche terminée ou arrêtée, la relance avec toute la conversation. Arrêter : garde la conversation pour la relancer."
            case .quick: return "Partout : sur le texte surligné, sinon sur ce qui est sous le curseur. La réponse arrive tout de suite."
            case .silent: return "Seulement si la question silencieuse est activée (Réglages › Discrétion) : envoie l'écran avec ta question préenregistrée, sans ouvrir de bulle. Échap annule."
            case .open: return "Partout."
            case .modes: return "Partout : active ou coupe le mode."
            }
        }
    }

    var group: Group {
        switch self {
        case .copyAnswer, .insertAnswer, .newConversation, .closeBubble: return .answer
        case .approveAction, .pauseAgent, .stopAgent: return .agent
        case .quickTranslate, .quickSummarize, .quickExplain, .quickCorrect, .quickHumanize: return .quick
        case .silentAsk: return .silent
        case .openBar, .openHistory, .openSettings: return .open
        case .toggleHumanize, .toggleDiscreet, .togglePrivate, .toggleAgentMode: return .modes
        }
    }

    var scope: CommandScope {
        switch self {
        case .copyAnswer, .insertAnswer, .newConversation: return .answer
        case .closeBubble: return .bubble
        case .approveAction: return .approval
        case .pauseAgent, .stopAgent: return .agent
        case .silentAsk: return .silent
        default: return .global
        }
    }

    var title: String {
        switch self {
        case .copyAnswer: return "Copier la réponse"
        case .insertAnswer: return "Insérer la réponse dans le champ actif"
        case .newConversation: return "Nouvelle conversation"
        case .closeBubble: return "Fermer la bulle / arrêter l'agent"
        case .approveAction: return "Autoriser l'action proposée"
        case .pauseAgent: return "Pause / reprise / relance de l'agent"
        case .stopAgent: return "Arrêter l'agent"
        case .quickTranslate: return "Traduire"
        case .quickSummarize: return "Résumer"
        case .quickExplain: return "Expliquer"
        case .quickCorrect: return "Corriger"
        case .quickHumanize: return "Humaniser"
        case .silentAsk: return "Poser la question silencieuse"
        case .openBar: return "Écrire une question"
        case .openHistory: return "Historique"
        case .openSettings: return "Réglages"
        case .toggleHumanize: return "Humanize"
        case .toggleDiscreet: return "Mode discret"
        case .togglePrivate: return "Mode privé"
        case .toggleAgentMode: return "Mode Agent"
        }
    }

    var symbol: String {
        switch self {
        case .copyAnswer: return "doc.on.doc"
        case .insertAnswer: return "text.insert"
        case .newConversation: return "arrow.counterclockwise"
        case .closeBubble: return "xmark"
        case .approveAction: return "checkmark.circle"
        case .pauseAgent: return "playpause"
        case .stopAgent: return "stop.circle"
        case .quickTranslate: return "character.bubble"
        case .quickSummarize: return "text.redaction"
        case .quickExplain: return "lightbulb"
        case .quickCorrect: return "checkmark.seal"
        case .quickHumanize: return "scribble"
        case .silentAsk: return "circle.dotted"
        case .openBar: return "text.cursor"
        case .openHistory: return "clock.arrow.circlepath"
        case .openSettings: return "gearshape"
        case .toggleHumanize: return "scribble.variable"
        case .toggleDiscreet: return "eye.circle"
        case .togglePrivate: return "eye.slash"
        case .toggleAgentMode: return "cursorarrow.click.2"
        }
    }

    var quickAction: QuickAction? {
        switch self {
        case .quickTranslate: return .translate
        case .quickSummarize: return .summarize
        case .quickExplain: return .explain
        case .quickCorrect: return .correct
        case .quickHumanize: return .humanize
        default: return nil
        }
    }

    /// Par défaut : déclencheur + une lettre (mêmes positions en AZERTY et QWERTY), Échap et ↩ seuls.
    var defaultBinding: KeyBinding {
        switch self {
        case .copyAnswer: return .linked(8, "C")
        case .insertAnswer: return .linked(34, "I")
        case .newConversation: return .linked(45, "N")
        case .closeBubble: return .plain(53, "Échap")
        case .approveAction: return .plain(36, "↩")
        case .pauseAgent: return .linked(35, "P")
        case .stopAgent: return .linked(1, "S")
        case .quickTranslate: return .linked(17, "T")
        case .quickSummarize: return .linked(15, "R")
        case .quickExplain: return .linked(14, "E")
        case .quickCorrect: return .linked(5, "G")
        case .quickHumanize: return .linked(4, "H")
        case .silentAsk: return .linked(2, "D")
        default: return .none
        }
    }
}

extension Command {
    /// Raccourci actuel, tel qu'affiché dans la bulle (ex. « ⌘ droit C »), ou nil s'il n'y en a pas.
    var shortcutLabel: String? {
        let config = KeyConfig.shared
        let b = config.binding(self)
        guard b.isUsable(trigger: config.trigger) else { return nil }
        return b.label(trigger: config.trigger)
    }

    /// Infobulle « Titre (raccourci) ».
    var helpText: String { shortcutLabel.map { "\(title) (\($0))" } ?? title }
}

/// Raccourci d'une commande.
///  • lié : les modificateurs du déclencheur (avec son côté) + une touche → suit le déclencheur s'il change ;
///  • personnalisé : une combinaison fixe (ou une touche seule comme Échap) ;
///  • aucun.
struct KeyBinding: Codable, Equatable, Sendable {
    var linked: Bool
    var keyCode: Int?
    var modifiers: UInt
    var keyName: String?

    static let none = KeyBinding(linked: false, keyCode: nil, modifiers: 0, keyName: nil)
    static func linked(_ code: Int, _ name: String) -> KeyBinding {
        KeyBinding(linked: true, keyCode: code, modifiers: 0, keyName: name)
    }
    static func plain(_ code: Int, _ name: String) -> KeyBinding {
        KeyBinding(linked: false, keyCode: code, modifiers: 0, keyName: name)
    }

    var isNone: Bool { keyCode == nil }
    var flags: NSEvent.ModifierFlags { NSEvent.ModifierFlags(rawValue: modifiers).intersection(Shortcut.relevant) }

    /// Touches à afficher.
    func keycaps(trigger: Shortcut) -> [String] {
        guard let keyCode else { return [] }
        var caps: [String]
        if linked {
            caps = Shortcut.symbols(for: trigger.flags)
            if trigger.isSingleModifier, let code = trigger.modifierKeyCode, let side = Shortcut.side(of: code) {
                caps = ["\(caps.first ?? "") \(side)"]
            }
        } else {
            caps = Shortcut.symbols(for: flags)
        }
        caps.append(keyName ?? "#\(keyCode)")
        return caps
    }

    func label(trigger: Shortcut) -> String { keycaps(trigger: trigger).joined(separator: " ") }

    /// Un raccourci lié n'a de sens que si le déclencheur comporte des modificateurs (sinon ce serait une touche seule).
    func isUsable(trigger: Shortcut) -> Bool {
        guard keyCode != nil else { return false }
        return !linked || !trigger.flags.isEmpty
    }

    /// L'événement clavier correspond-il à ce raccourci ?
    func matches(code: Int, flags: NSEvent.ModifierFlags, raw: UInt64, trigger: Shortcut) -> Bool {
        guard let keyCode, keyCode == code, isUsable(trigger: trigger) else { return false }
        let f = flags.subtracting(.function)
        if linked {
            guard f == trigger.flags.subtracting(.function) else { return false }
            // Déclencheur sur une seule touche modificatrice : on exige ce côté-là précisément.
            if trigger.isSingleModifier, let key = trigger.modifierKeyCode, let bit = Shortcut.sideBits[key] {
                let other = Shortcut.twin[key].flatMap { Shortcut.sideBits[$0] } ?? 0
                return raw & bit != 0 && raw & other == 0
            }
            return true
        }
        return f == self.flags.subtracting(.function)
    }

    /// Identité « physique » pour détecter les conflits entre commandes.
    func signature(trigger: Shortcut) -> String? {
        guard let keyCode, isUsable(trigger: trigger) else { return nil }
        if linked {
            let side = trigger.isSingleModifier ? (trigger.modifierKeyCode ?? 0) : 0
            return "\(trigger.flags.subtracting(.function).rawValue)-\(side)-\(keyCode)"
        }
        return "\(flags.subtracting(.function).rawValue)-0-\(keyCode)"
    }
}

/// Configuration clavier lue à chaque frappe par l'event tap : gardée en mémoire (thread-safe),
/// rechargée quand les réglages changent.
final class KeyConfig: @unchecked Sendable {
    static let shared = KeyConfig()

    private let lock = NSLock()
    private var _trigger = Shortcut.default
    private var _bindings: [Command: KeyBinding] = [:]

    init() { reload() }

    var trigger: Shortcut { lock.withLock { _trigger } }
    var bindings: [Command: KeyBinding] { lock.withLock { _bindings } }

    func binding(_ c: Command) -> KeyBinding { lock.withLock { _bindings[c] ?? c.defaultBinding } }

    func reload() {
        let trigger = Prefs.shortcut
        let stored = Prefs.storedBindings
        var all: [Command: KeyBinding] = [:]
        for c in Command.allCases { all[c] = stored[c.rawValue] ?? c.defaultBinding }
        lock.withLock {
            _trigger = trigger
            _bindings = all
        }
    }
}

extension Prefs {
    static var storedBindings: [String: KeyBinding] {
        guard let data = UserDefaults.standard.data(forKey: PrefKey.bindings),
              let b = try? JSONDecoder().decode([String: KeyBinding].self, from: data) else { return [:] }
        return b
    }

    static func setBinding(_ b: KeyBinding?, for c: Command) {
        var all = storedBindings
        all[c.rawValue] = b
        UserDefaults.standard.set(try? JSONEncoder().encode(all), forKey: PrefKey.bindings)
        KeyConfig.shared.reload()
    }

    static func resetAllBindings() {
        UserDefaults.standard.removeObject(forKey: PrefKey.bindings)
        KeyConfig.shared.reload()
    }
}
