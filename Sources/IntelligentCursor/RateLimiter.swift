import Foundation

/// Limite facultative des appels à l'API (Réglages › Intelligence), désactivée par défaut et personnalisable :
/// N appels par période (secondes, minutes ou heures) et, si on veut, un écart minimal entre deux appels.
/// Au-delà, l'appel suivant attend qu'une place se libère (fenêtre glissante) au lieu d'échouer.
/// Compte tous les appels : questions, agent, tâches en arrière-plan, tous fournisseurs.
@MainActor
enum RateLimiter {
    private static var stamps: [Date] = []
    /// Prévenu chaque seconde d'attente (secondes restantes), puis avec nil quand l'appel repart.
    static var onWait: ((Int?) -> Void)?

    /// Secondes à attendre avant le prochain appel (0 : il peut partir).
    private static func delay(now: Date) -> TimeInterval {
        let window = Prefs.rateLimitWindow
        let gap = TimeInterval(Prefs.rateLimitMinGap)
        stamps.removeAll { now.timeIntervalSince($0) >= max(window, gap) }
        var wait: TimeInterval = 0
        let inWindow = stamps.filter { now.timeIntervalSince($0) < window }
        if inWindow.count >= Prefs.rateLimitCount, let oldest = inWindow.first {
            wait = window - now.timeIntervalSince(oldest)
        }
        if gap > 0, let last = stamps.last { wait = max(wait, gap - now.timeIntervalSince(last)) }
        return wait
    }

    static func acquire() async throws {
        var waited = false
        while Prefs.rateLimitEnabled {
            let wait = delay(now: Date())
            guard wait > 0 else { break }
            if !waited { log.notice("Limite d'appels atteinte : attente de \(Int(wait.rounded(.up)), privacy: .public) s") }
            waited = true
            onWait?(max(1, Int(wait.rounded(.up))))
            // Revérifie chaque seconde (compte à rebours, réglage modifié entre-temps).
            try await Task.sleep(for: .seconds(min(max(wait, 0.05), 1)))
        }
        if waited { onWait?(nil) }
        stamps.append(Date())
    }

    /// « 42 s », « 3 min 05 s », « 1 h 12 min ».
    nonisolated static func format(_ s: Int) -> String {
        if s < 60 { return "\(s) s" }
        if s < 3600 { return String(format: "%d min %02d s", s / 60, s % 60) }
        return String(format: "%d h %02d min", s / 3600, (s % 3600) / 60)
    }
}
