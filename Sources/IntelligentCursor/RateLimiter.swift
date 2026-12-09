import Foundation

/// Limite facultative du nombre d'appels à l'API par minute (Réglages › Intelligence), désactivée par défaut.
/// Au-delà, l'appel suivant attend qu'une place se libère (fenêtre glissante de 60 s) au lieu d'échouer.
/// Compte tous les appels : questions, agent, tâches en arrière-plan, tous fournisseurs.
@MainActor
enum RateLimiter {
    private static var stamps: [Date] = []
    /// Prévenu chaque seconde d'attente (secondes restantes), puis avec nil quand l'appel repart.
    static var onWait: ((Int?) -> Void)?

    static func acquire() async throws {
        var waited = false
        while Prefs.rateLimitEnabled {
            let now = Date()
            stamps.removeAll { now.timeIntervalSince($0) >= 60 }
            guard stamps.count >= Prefs.rateLimitPerMinute, let oldest = stamps.first else { break }
            let wait = 60 - now.timeIntervalSince(oldest)
            if !waited { log.notice("Limite d'appels atteinte (\(Prefs.rateLimitPerMinute, privacy: .public)/min) : attente") }
            waited = true
            onWait?(max(1, Int(wait.rounded(.up))))
            // Revérifie chaque seconde (compte à rebours, réglage modifié entre-temps).
            try await Task.sleep(for: .seconds(min(max(wait, 0.05), 1)))
        }
        if waited { onWait?(nil) }
        stamps.append(Date())
    }
}
