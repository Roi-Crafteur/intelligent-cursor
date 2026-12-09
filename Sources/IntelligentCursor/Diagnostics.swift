import AppKit

/// En-tête du journal exporté : de quoi comprendre une panne sans rien de personnel
/// (ni clé API, ni question, ni réponse, ni texte tapé).
@MainActor
enum Diagnostics {
    static func header() -> String {
        let p = ProcessInfo.processInfo
        let provider = Provider.current
        func yes(_ b: Bool) -> String { b ? "oui" : "non" }
        var lines = [
            "Intelligent Cursor — journal de diagnostic",
            "Exporté le : \(Date().formatted(date: .long, time: .standard))",
            "",
            "Version : \(Updater.shared.currentVersion)",
            "macOS : \(p.operatingSystemVersionString)",
            "Mac : \(model()) · \(ProcessInfo.processInfo.processorCount) cœurs · \(p.physicalMemory / 1_073_741_824) Go",
            "Écrans : \(NSScreen.screens.map { "\(Int($0.frame.width))×\(Int($0.frame.height))@\(Int($0.backingScaleFactor))x" }.joined(separator: ", "))",
            "",
            "Autorisations — accessibilité : \(yes(HotkeyMonitor.isTrusted)), enregistrement de l'écran : \(yes(ScreenCapturer.hasPermission)), micro : \(yes(SpeechRecognizer.hasPermissions))",
            "Fournisseur : \(provider.label) · clé enregistrée : \(yes(provider.key != nil)) · prêt : \(yes(provider.isReady))",
            "Modèle : \(provider == .anthropic ? Prefs.model.label : provider.model)",
            "Déclencheur : \(Prefs.shortcut.keycaps().joined())",
            "Mode discret : \(yes(Prefs.discreet)) (\(Prefs.discreetVisibility.label)) · mode privé : \(yes(Prefs.privateMode))",
            "Question silencieuse : \(Prefs.silentEnabled ? "oui, \(Prefs.silentDelivery.label), raccourci \(Command.silentAsk.shortcutLabel ?? "aucun")" : "non")",
            "Limite d'appels : \(Prefs.rateLimitEnabled ? "oui" : "non") · journal détaillé : \(yes(Prefs.verboseLog))",
        ]
        lines.append(String(repeating: "─", count: 60))
        return lines.joined(separator: "\n") + "\n"
    }

    private static func model() -> String {
        var size = 0
        sysctlbyname("hw.model", nil, &size, nil, 0)
        guard size > 0 else { return "?" }
        var buf = [CChar](repeating: 0, count: size)
        sysctlbyname("hw.model", &buf, &size, nil, 0)
        return String(cString: buf)
    }

    /// Fenêtre « Enregistrer » puis écriture de l'en-tête + journal. Renvoie le fichier écrit.
    @discardableResult
    static func export() -> URL? {
        let panel = NSSavePanel()
        let stamp = Date().formatted(.iso8601.year().month().day().dateSeparator(.dash))
        panel.nameFieldStringValue = "Intelligent Cursor - journal \(stamp).txt"
        panel.allowedContentTypes = [.plainText]
        panel.canCreateDirectories = true
        NSApp.activate(ignoringOtherApps: true)
        guard panel.runModal() == .OK, let url = panel.url else { return nil }
        do {
            try (header() + LogFile.shared.read()).write(to: url, atomically: true, encoding: .utf8)
            log.notice("Journal exporté")
            NSWorkspace.shared.activateFileViewerSelecting([url])
            return url
        } catch {
            log.error("Export du journal : \(error.localizedDescription)")
            return nil
        }
    }
}
