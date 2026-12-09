import AppKit
import SwiftUI

/// Raccourci d'activation choisi par l'utilisateur.
///  • Modificateurs seuls (ex. ⌘, ⌃⌥, fn) : maintenir = parler, double appui = barre de chat.
///  • Combinaison avec une touche (ex. ⌥Espace, ⌃⇧K, F5) : maintenir = parler, appui bref = barre de chat.
struct Shortcut: Codable, Equatable {
    var keyCode: Int?            // nil = modificateurs seuls
    var modifiers: UInt          // NSEvent.ModifierFlags (rawValue)
    var modifierKeyCode: Int?    // touche modificatrice précise (gauche/droite) si une seule
    var keyName: String?

    static let relevant: NSEvent.ModifierFlags = [.control, .option, .shift, .command, .function]
    /// Par défaut : ⌘ droit seul.
    static let `default` = Shortcut(keyCode: nil, modifiers: NSEvent.ModifierFlags.command.rawValue,
                                    modifierKeyCode: 54, keyName: nil)

    var flags: NSEvent.ModifierFlags { NSEvent.ModifierFlags(rawValue: modifiers).intersection(Self.relevant) }
    var isModifierOnly: Bool { keyCode == nil }
    var isSingleModifier: Bool { isModifierOnly && Self.symbols(for: flags).count == 1 }

    /// Touches à afficher, une « keycap » par élément.
    func keycaps() -> [String] {
        var caps = Self.symbols(for: flags)
        if isSingleModifier, let code = modifierKeyCode, let side = Self.side(of: code) {
            caps = ["\(caps[0]) \(side)"]
        }
        if let keyName { caps.append(keyName) }
        return caps
    }

    var usageHint: String {
        isModifierOnly ? "Maintenir : parler   ·   Double appui : écrire"
                       : "Maintenir : parler   ·   Appui bref : écrire"
    }

    static func symbols(for f: NSEvent.ModifierFlags) -> [String] {
        var s: [String] = []
        if f.contains(.function) { s.append("fn") }
        if f.contains(.control) { s.append("⌃") }
        if f.contains(.option) { s.append("⌥") }
        if f.contains(.shift) { s.append("⇧") }
        if f.contains(.command) { s.append("⌘") }
        return s
    }

    /// Bits « côté » fournis par macOS dans les drapeaux bruts (IOLLEvent.h).
    static let sideBits: [Int: UInt64] = [
        59: 0x0001, 62: 0x2000,   // ⌃ gauche / droit
        56: 0x0002, 60: 0x0004,   // ⇧ gauche / droit
        55: 0x0008, 54: 0x0010,   // ⌘ gauche / droit
        58: 0x0020, 61: 0x0040,   // ⌥ gauche / droit
    ]
    static let twin: [Int: Int] = [59: 62, 62: 59, 56: 60, 60: 56, 55: 54, 54: 55, 58: 61, 61: 58]

    static let modifierKeyCodes: Set<Int> = [54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 179]

    static func side(of code: Int) -> String? {
        switch code {
        case 54, 60, 61, 62: return "droit"
        case 55, 56, 58, 59: return "gauche"
        default: return nil
        }
    }

    static func name(forKeyCode code: Int, characters: String?) -> String {
        let special: [Int: String] = [
            49: "Espace", 36: "↩", 48: "⇥", 51: "⌫", 117: "⌦", 53: "Échap",
            123: "←", 124: "→", 125: "↓", 126: "↑", 115: "↖", 119: "↘", 116: "⇞", 121: "⇟",
            122: "F1", 120: "F2", 99: "F3", 118: "F4", 96: "F5", 97: "F6", 98: "F7", 100: "F8",
            101: "F9", 109: "F10", 103: "F11", 111: "F12", 105: "F13", 107: "F14", 113: "F15",
            106: "F16", 64: "F17", 79: "F18", 80: "F19", 90: "F20",
        ]
        if let s = special[code] { return s }
        let c = (characters ?? "").trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        return c.isEmpty ? "#\(code)" : c
    }

    static func isFunctionKey(_ code: Int) -> Bool {
        [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111, 105, 107, 113, 106, 64, 79, 80, 90].contains(code)
    }
}

extension Prefs {
    static var shortcut: Shortcut {
        get {
            guard let data = UserDefaults.standard.data(forKey: PrefKey.shortcut),
                  let s = try? JSONDecoder().decode(Shortcut.self, from: data) else { return .default }
            return s
        }
        set {
            UserDefaults.standard.set(try? JSONEncoder().encode(newValue), forKey: PrefKey.shortcut)
            KeyConfig.shared.reload()
        }
    }
}

// MARK: - Enregistreur de raccourci

/// Champ « clique puis appuie sur ta combinaison ».
struct ShortcutRecorder: View {
    @Binding var shortcut: Shortcut
    @State private var recording = false
    @State private var live: [String] = []
    @State private var message: String?
    @State private var monitor: Any?
    @State private var peak: NSEvent.ModifierFlags = []
    @State private var lastModifierCode: Int?
    @State private var hover = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Button(action: toggle) {
                HStack(spacing: 6) {
                    if recording && live.isEmpty {
                        Text("Appuie sur ta combinaison…")
                            .font(.system(size: 13, weight: .medium))
                            .foregroundStyle(.secondary)
                    } else {
                        ForEach(recording ? live : shortcut.keycaps(), id: \.self) { Keycap(text: $0) }
                    }
                    Spacer(minLength: 12)
                    Image(systemName: recording ? "record.circle" : "pencil")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(recording ? Color.red : Color.secondary)
                        .symbolEffect(.pulse, isActive: recording)
                }
                .padding(.horizontal, 10)
                .frame(height: 40)
                .frame(minWidth: 240)
                .background(
                    RoundedRectangle(cornerRadius: 10, style: .continuous)
                        .fill(Color.primary.opacity(hover || recording ? 0.07 : 0.04))
                )
                .overlay(
                    RoundedRectangle(cornerRadius: 10, style: .continuous)
                        .strokeBorder(recording ? Palette.accent : Color.primary.opacity(0.1), lineWidth: recording ? 1.5 : 1)
                )
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .onHover { hover = $0 }

            Text(message ?? (recording ? "Échap pour annuler" : shortcut.usageHint))
                .font(.system(size: 11.5))
                .foregroundStyle(message == nil ? Color.secondary : Color.orange)
        }
        .onDisappear(perform: stop)
    }

    private func toggle() { recording ? stop() : start() }

    private func start() {
        recording = true
        HotkeyMonitor.isRecordingShortcut = true
        live = []
        message = nil
        peak = []
        lastModifierCode = nil
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.flagsChanged, .keyDown]) { e in
            handle(e)
            return nil
        }
    }

    private func stop() {
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
        recording = false
        HotkeyMonitor.isRecordingShortcut = false
        live = []
    }

    private func handle(_ e: NSEvent) {
        let flags = e.modifierFlags.intersection(Shortcut.relevant)
        switch e.type {
        case .flagsChanged:
            if flags.isEmpty {
                // Tout est relâché sans touche : raccourci « modificateurs seuls ».
                if !peak.isEmpty {
                    let single = Shortcut.symbols(for: peak).count == 1
                    shortcut = Shortcut(keyCode: nil, modifiers: peak.rawValue,
                                        modifierKeyCode: single ? lastModifierCode : nil, keyName: nil)
                    stop()
                }
            } else {
                peak.formUnion(flags)
                lastModifierCode = Int(e.keyCode)
                live = Shortcut.symbols(for: peak)
            }
        case .keyDown:
            let code = Int(e.keyCode)
            if code == 53 && flags.isEmpty { stop(); return }
            let mods = flags.subtracting(Shortcut.isFunctionKey(code) || (123...126).contains(code) ? [.function] : [])
            if mods.isEmpty && !Shortcut.isFunctionKey(code) {
                message = "Ajoute au moins une touche ⌘, ⌥, ⌃ ou ⇧ (ou utilise une touche F)."
                return
            }
            shortcut = Shortcut(keyCode: code, modifiers: mods.rawValue, modifierKeyCode: nil,
                                keyName: Shortcut.name(forKeyCode: code, characters: e.charactersIgnoringModifiers))
            stop()
        default:
            break
        }
    }
}

struct Keycap: View {
    var text: String

    var body: some View {
        Text(text)
            .font(.system(size: 13, weight: .semibold, design: .rounded))
            .padding(.horizontal, 9)
            .frame(minWidth: 28, minHeight: 26)
            .background(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(Color(nsColor: .controlBackgroundColor))
                    .shadow(color: .black.opacity(0.18), radius: 0.5, y: 1)
            )
            .overlay(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .strokeBorder(Color.primary.opacity(0.12), lineWidth: 0.5)
            )
    }
}
