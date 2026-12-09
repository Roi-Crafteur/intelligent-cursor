import AppKit
import ApplicationServices

/// Lit le texte surligné dans l'app au premier plan.
///  1. Accessibilité : texte sélectionné de l'élément actif, puis de ses parents
///     (dans une page web, l'élément « actif » n'est souvent pas celui où se trouve le surlignage) ;
///  2. Accessibilité des pages web (WebKit / Chromium) : plage de texte sélectionnée ;
///  3. en dernier recours, copie simulée (⌘C), puis le presse-papiers d'origine est remis.
@MainActor
enum SelectionReader {
    /// Éditeurs de code qui copient toute la ligne quand rien n'est sélectionné : pas de ⌘C simulé.
    private static let noCopyFallback = [
        "com.microsoft.VSCode", "com.todesktop.230313mzl4w4u92", "com.visualstudio.code.oss",
        "com.sublimetext.4", "dev.zed.Zed", "com.jetbrains.", "com.google.android.studio",
    ]

    /// `allowCopy` : false si notre bulle a le clavier (le ⌘C simulé arriverait chez nous).
    static func read(allowCopy: Bool = true) async -> String? {
        guard AXIsProcessTrusted(), let app = NSWorkspace.shared.frontmostApplication,
              app.processIdentifier != ProcessInfo.processInfo.processIdentifier else { return nil }
        let name = app.bundleIdentifier ?? app.localizedName ?? "?"
        if let text = accessibilityText(pid: app.processIdentifier) {
            log.notice("Sélection lue (Accessibilité, \(name, privacy: .public), \(text.count, privacy: .public) car.)")
            return clamp(text)
        }
        let id = app.bundleIdentifier ?? ""
        guard allowCopy, !noCopyFallback.contains(where: { id.hasPrefix($0) }) else {
            log.notice("Pas de sélection lisible dans \(name, privacy: .public)")
            return nil
        }
        let text = await copyFallback()
        log.notice("Sélection \(text == nil ? "absente" : "lue par copie", privacy: .public) (\(name, privacy: .public))")
        return text.map(clamp)
    }

    private static func clamp(_ text: String) -> String {
        text.count > 20_000 ? String(text.prefix(20_000)) : text
    }

    // MARK: - Accessibilité

    private static func accessibilityText(pid: pid_t) -> String? {
        let appElement = AXUIElementCreateApplication(pid)
        // Les apps Electron (Cursor, VS Code, Slack…) et Chrome n'exposent leur contenu qu'à la demande.
        AXUIElementSetAttributeValue(appElement, "AXManualAccessibility" as CFString, kCFBooleanTrue)
        AXUIElementSetMessagingTimeout(appElement, 0.25)

        var focused = element(appElement, kAXFocusedUIElementAttribute)
        if focused == nil {
            // Première demande : l'arbre d'accessibilité se construit, on réessaie.
            usleep(60_000)
            focused = element(appElement, kAXFocusedUIElementAttribute)
        }
        guard var current = focused else { return nil }
        // L'élément actif, puis jusqu'à 8 parents (zone de texte → page web → fenêtre).
        for _ in 0..<9 {
            if let t = nonEmpty(attribute(current, kAXSelectedTextAttribute)) { return t }
            if let t = webSelection(current) { return t }
            guard let parent = element(current, kAXParentAttribute) else { break }
            current = parent
        }
        return nil
    }

    /// Pages web : plage sélectionnée (« text marker range ») convertie en texte.
    private static func webSelection(_ el: AXUIElement) -> String? {
        guard let range = attribute(el, "AXSelectedTextMarkerRange") else { return nil }
        var value: CFTypeRef?
        guard AXUIElementCopyParameterizedAttributeValue(el, "AXStringForTextMarkerRange" as CFString, range, &value) == .success
        else { return nil }
        return nonEmpty(value)
    }

    private static func attribute(_ el: AXUIElement, _ name: String) -> CFTypeRef? {
        var value: CFTypeRef?
        return AXUIElementCopyAttributeValue(el, name as CFString, &value) == .success ? value : nil
    }

    private static func element(_ el: AXUIElement, _ name: String) -> AXUIElement? {
        guard let v = attribute(el, name), CFGetTypeID(v) == AXUIElementGetTypeID() else { return nil }
        return (v as! AXUIElement)
    }

    private static func nonEmpty(_ v: CFTypeRef?) -> String? {
        guard let s = v as? String else { return nil }
        let t = s.trimmingCharacters(in: .whitespacesAndNewlines)
        return t.isEmpty ? nil : t
    }

    // MARK: - Copie simulée

    private static func copyFallback() async -> String? {
        let pb = NSPasteboard.general
        let saved = Paster.snapshot(pb)
        let before = pb.changeCount
        do { try await InputController.key("super+c") } catch { return nil }
        // L'app met parfois quelques dizaines de ms à remplir le presse-papiers.
        for _ in 0..<8 {
            try? await Task.sleep(for: .milliseconds(25))
            if pb.changeCount != before { break }
        }
        guard pb.changeCount != before else { return nil }   // rien n'était sélectionné
        let text = pb.string(forType: .string)
        pb.clearContents()
        if !saved.isEmpty { pb.writeObjects(saved) }
        return nonEmpty(text as CFTypeRef?)
    }
}

/// Actions en un clic, sur la sélection si elle existe, sinon sur ce qui est sous le curseur.
enum QuickAction: String, CaseIterable, Identifiable {
    case translate, summarize, explain, correct, humanize

    var id: String { rawValue }

    var title: String {
        switch self {
        case .translate: return "Traduire"
        case .summarize: return "Résumer"
        case .explain: return "Expliquer"
        case .correct: return "Corriger"
        case .humanize: return "Humaniser"
        }
    }

    var symbol: String {
        switch self {
        case .translate: return "character.bubble"
        case .summarize: return "text.redaction"
        case .explain: return "lightbulb"
        case .correct: return "checkmark.seal"
        case .humanize: return "scribble"
        }
    }

    /// Question envoyée à Claude.
    func prompt(hasSelection: Bool) -> String {
        let target = hasSelection ? "le texte sélectionné" : "ce qui est sous mon curseur (ou le contenu principal visible)"
        switch self {
        case .translate:
            return "Traduis \(target). S'il est en français, traduis-le en anglais ; sinon, en français. Mets uniquement la traduction dans <answer>."
        case .summarize:
            return "Résume \(target) en quelques points essentiels."
        case .explain:
            return "Explique \(target) simplement et clairement."
        case .correct:
            return "Corrige l'orthographe, la grammaire et la ponctuation de \(target), sans changer le sens ni le ton. Mets uniquement le texte corrigé dans <answer>, puis liste brièvement les corrections importantes."
        case .humanize:
            return "Réécris \(target) dans le style Humanize ci-dessous, sans changer le fond. Mets uniquement le texte réécrit dans <answer>, sans rien d'autre.\n\nStyle Humanize : \(Assistant.humanizeStyle)"
        }
    }
}
