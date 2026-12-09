import AppKit

/// Colle un texte dans le champ actif de l'app au premier plan (⌘V simulé),
/// puis rend au presse-papiers son contenu d'origine.
@MainActor
enum Paster {
    static func paste(_ text: String) async {
        let pb = NSPasteboard.general
        let saved = snapshot(pb)
        pb.clearContents()
        pb.setString(text, forType: .string)
        let ours = pb.changeCount

        do { try await InputController.key("super+v") } catch {
            log.error("Insertion : ⌘V impossible (\(error.localizedDescription, privacy: .public))")
        }
        log.notice("Réponse insérée dans \(NSWorkspace.shared.frontmostApplication?.localizedName ?? "?", privacy: .public)")

        // Laisse l'app lire le presse-papiers, puis restaure (sauf si quelqu'un a copié entre-temps).
        try? await Task.sleep(for: .milliseconds(500))
        guard pb.changeCount == ours, !saved.isEmpty else { return }
        pb.clearContents()
        pb.writeObjects(saved)
    }

    static func snapshot(_ pb: NSPasteboard) -> [NSPasteboardItem] {
        (pb.pasteboardItems ?? []).map { item in
            let copy = NSPasteboardItem()
            for type in item.types {
                if let data = item.data(forType: type) { copy.setData(data, forType: type) }
            }
            return copy
        }
    }
}
