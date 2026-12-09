import SwiftUI

enum Phase: Equatable {
    case idle
    case listening   // raccourci maintenu : on écoute et on filme
    case typing      // barre de chat ouverte, en attente d'une question
    case thinking    // requête envoyée, en attente du premier mot
    case answering   // réponse en cours / terminée
    case error

    /// La barre de chat est ouverte.
    var isOpen: Bool { self == .typing || self == .thinking || self == .answering || self == .error }
    /// La carte de réponse sous la barre est visible.
    var showsCard: Bool { self == .thinking || self == .answering || self == .error }
}

@MainActor
final class AppState: ObservableObject {
    @Published var phase: Phase = .idle
    @Published var question = ""
    @Published var transcript = ""
    @Published var answer = ""
    @Published var isStreaming = false
    @Published var errorMessage: String?
    @Published var note: String?
    @Published var levels: [CGFloat] = Array(repeating: 0, count: 22)
    @Published var frameCount = 0
    @Published var pointCount = 0
    @Published var followUp = false
    @Published var modelName = ""
    @Published var typed = ""
    @Published var focusField = 0          // incrémenté pour demander le focus du champ
    /// Texte sélectionné dans l'app au premier plan au moment du déclenchement.
    @Published var selection: String?
    /// Réponse « pure » (balise <answer>) : affichée dans un champ à part, copiable avec ⌘ droit + C.
    @Published var finalAnswer: String?
    /// Ce que Claude fait en ce moment (recherche web, appel d'API…).
    @Published var activity: String?
    @Published var copyFlash = 0           // incrémenté à chaque copie (retour visuel)
    /// ⌥ maintenu au-dessus de la bulle traversante : elle devient cliquable.
    @Published var bubbleClickable = false

    // Modes (relus à chaque ouverture).
    @Published var discreet = false
    /// Une question silencieuse est en cours (son point est affiché).
    @Published var silentActive = false
    @Published var privateMode = false
    @Published var humanize = false

    // Mode Agent.
    @Published var agentArmed = false            // la prochaine question est une tâche à exécuter
    @Published var agentRunning = false
    @Published var agentSteps: [AgentRunner.Step] = []
    @Published var narration = ""
    @Published var pendingApproval: String?
    @Published var agentAuto = false             // actions exécutées sans confirmation
    @Published var isAgentTask = false
    /// L'agent attend que l'utilisateur le relance (il a la main sur la souris et le clavier).
    @Published var agentPaused = false
    /// La tâche terminée ou arrêtée peut être relancée (la conversation de l'agent est gardée).
    @Published var agentCanResume = false

    // Pièces jointes de la prochaine question.
    @Published var attachments: [Attachment] = []
    /// Nombre de pièces jointes envoyées avec la question affichée.
    @Published var sentAttachments = 0

    func addAttachments(_ urls: [URL]) {
        for url in urls {
            guard let a = Attachment(url: url), !attachments.contains(a), attachments.count < 20 else { continue }
            attachments.append(a)
        }
    }

    /// Pièces jointes à envoyer maintenant (la liste est vidée).
    func takeAttachments() -> [Attachment] {
        let list = attachments
        attachments = []
        sentAttachments = list.count
        return list
    }

    // Orientation de l'interface autour du curseur (bords de l'écran).
    @Published var growsLeft = false
    @Published var growsUp = false

    var canType: Bool {
        phase == .typing || phase == .error || agentPaused || (phase == .answering && !isStreaming && !agentRunning)
    }

    func reset(to phase: Phase) {
        self.phase = phase
        question = ""
        transcript = ""
        answer = ""
        isStreaming = false
        errorMessage = nil
        note = nil
        levels = Array(repeating: 0, count: levels.count)
        frameCount = 0
        pointCount = 0
        typed = ""
        agentRunning = false
        agentSteps = []
        narration = ""
        pendingApproval = nil
        isAgentTask = false
        agentPaused = false
        agentCanResume = false
        attachments = []
        sentAttachments = 0
        selection = nil
        finalAnswer = nil
        activity = nil
        discreet = Prefs.discreet
        privateMode = Prefs.privateMode
        humanize = Prefs.humanize
        agentArmed = Prefs.agentMode
    }

    func push(level: Float) {
        levels.removeFirst()
        levels.append(CGFloat(level))
    }

    func fail(_ message: String) {
        errorMessage = message
        isStreaming = false
        phase = .error
    }
}

/// État du pointeur compagnon (la flèche lumineuse qui va montrer des éléments à l'écran).
@MainActor
final class PointerState: ObservableObject {
    @Published var label = ""
    @Published var arrivals = 0
}
