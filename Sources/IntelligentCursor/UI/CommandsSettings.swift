import SwiftUI

/// Réglages › Commandes : le déclencheur et le raccourci de chaque action.
/// Par défaut, les raccourcis sont « liés » au déclencheur : si ⌘ droit devient ⌘ gauche,
/// Copier passe de ⌘ droit + C à ⌘ gauche + C, et ainsi de suite.
struct CommandsSettings: View {
    @State private var trigger = Prefs.shortcut
    @State private var bindings = KeyConfig.shared.bindings

    var body: some View {
        Form {
            Section {
                ShortcutRecorder(shortcut: $trigger)
                    .onChange(of: trigger) { _, s in
                        Prefs.shortcut = s
                        reload()
                    }
                    .padding(.vertical, 4)
                if trigger != .default {
                    Button("Revenir à ⌘ droit") { trigger = .default }
                        .buttonStyle(.link)
                }
            } header: {
                Text("Déclencheur")
            } footer: {
                Text("Maintenir : parler · Double appui : écrire (ou envoyer le texte surligné). Les raccourcis marqués \(Image(systemName: "link")) utilisent ce déclencheur : si tu le changes, ils suivent.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }

            if trigger.flags.isEmpty {
                Section {
                    Label("Ton déclencheur n'a pas de touche ⌘, ⌥, ⌃ ou ⇧ : les raccourcis liés sont désactivés. Donne-leur une combinaison complète.",
                          systemImage: "exclamationmark.triangle.fill")
                        .font(.system(size: 12))
                        .foregroundStyle(.orange)
                }
            }

            ForEach(Command.Group.allCases) { group in
                Section {
                    ForEach(Command.allCases.filter { $0.group == group }) { command in
                        CommandRow(command: command,
                                   binding: bindings[command] ?? command.defaultBinding,
                                   trigger: trigger,
                                   conflict: conflicts[command]) { new in
                            Prefs.setBinding(new, for: command)
                            reload()
                        }
                    }
                } header: {
                    Text(group.rawValue)
                } footer: {
                    Text(group.footer)
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                }
            }

            Section {
                HStack {
                    Text("Clique sur un raccourci puis appuie sur une touche : seule, elle s'ajoute au déclencheur ; avec ⌘ ⌥ ⌃ ⇧, la combinaison est utilisée telle quelle.")
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer()
                    Button("Tout réinitialiser") {
                        Prefs.resetAllBindings()
                        reload()
                    }
                }
            }
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
        .onAppear(perform: reload)
    }

    private func reload() {
        KeyConfig.shared.reload()
        bindings = KeyConfig.shared.bindings
    }

    /// Commandes dont le raccourci est identique à celui d'une autre (dans un contexte qui peut se chevaucher),
    /// ou à celui du déclencheur.
    private var conflicts: [Command: String] {
        var result: [Command: String] = [:]
        var seen: [String: Command] = [:]
        let triggerSig: String? = trigger.keyCode.map { "\(trigger.flags.subtracting(.function).rawValue)-0-\($0)" }
        for c in Command.allCases {
            guard let sig = (bindings[c] ?? c.defaultBinding).signature(trigger: trigger) else { continue }
            if sig == triggerSig { result[c] = "identique au déclencheur" }
            if let other = seen[sig], Self.overlap(other.scope, c.scope) {
                result[c] = "même raccourci que « \(other.title) »"
                result[other] = "même raccourci que « \(c.title) »"
            } else {
                seen[sig] = c
            }
        }
        return result
    }

    private static func overlap(_ a: CommandScope, _ b: CommandScope) -> Bool {
        // Les contextes « réponse » et « validation de l'agent » ne sont jamais actifs en même temps.
        !((a == .answer && b == .approval) || (a == .approval && b == .answer))
    }
}

private struct CommandRow: View {
    var command: Command
    var binding: KeyBinding
    var trigger: Shortcut
    var conflict: String?
    var onChange: (KeyBinding?) -> Void

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: command.symbol)
                .font(.system(size: 13))
                .frame(width: 20)
                .foregroundStyle(.secondary)
            VStack(alignment: .leading, spacing: 2) {
                Text(command.title)
                if let conflict {
                    Text("Conflit : \(conflict)")
                        .font(.system(size: 10.5))
                        .foregroundStyle(.orange)
                } else if !binding.isNone && !binding.isUsable(trigger: trigger) {
                    Text("Inactif : le déclencheur n'a pas de modificateur")
                        .font(.system(size: 10.5))
                        .foregroundStyle(.orange)
                }
            }
            Spacer()
            BindingRecorder(command: command, binding: binding, trigger: trigger, onChange: onChange)
        }
    }
}

/// Bouton « clique puis appuie sur une touche » pour une commande.
private struct BindingRecorder: View {
    var command: Command
    var binding: KeyBinding
    var trigger: Shortcut
    var onChange: (KeyBinding?) -> Void

    @State private var recording = false
    @State private var monitor: Any?
    @State private var message: String?
    @State private var hover = false

    /// Touches qui peuvent servir seules (sans modificateur).
    private static let standalone: Set<Int> = [53, 36, 76, 48, 49, 51, 117, 123, 124, 125, 126, 115, 119, 116, 121]

    var body: some View {
        HStack(spacing: 6) {
            VStack(alignment: .trailing, spacing: 3) {
                Button(action: toggle) {
                    HStack(spacing: 4) {
                        if recording {
                            Text("Appuie sur une touche…")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundStyle(.secondary)
                        } else if binding.isNone {
                            Text("Aucun")
                                .font(.system(size: 12))
                                .foregroundStyle(.tertiary)
                        } else {
                            if binding.linked {
                                Image(systemName: "link")
                                    .font(.system(size: 9.5, weight: .semibold))
                                    .foregroundStyle(Palette.accent)
                                    .help("Lié au déclencheur")
                            }
                            ForEach(binding.keycaps(trigger: trigger), id: \.self) { SmallKeycap(text: $0) }
                        }
                    }
                    .padding(.horizontal, 8)
                    .frame(minWidth: 110, minHeight: 28, alignment: .trailing)
                    .background(RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(Color.primary.opacity(hover || recording ? 0.07 : 0.03)))
                    .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .strokeBorder(recording ? Palette.accent : Color.primary.opacity(0.08), lineWidth: recording ? 1.5 : 1))
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .onHover { hover = $0 }
                .help(recording ? "Clique à nouveau pour annuler" : "Cliquer pour changer le raccourci")
                if let message {
                    Text(message).font(.system(size: 10.5)).foregroundStyle(.orange)
                }
            }

            Menu {
                if !binding.isNone {
                    Button(binding.linked ? "Ne plus lier au déclencheur" : "Lier au déclencheur") {
                        var b = binding
                        if b.linked {
                            b.linked = false
                            b.modifiers = trigger.flags.rawValue
                        } else {
                            b.linked = true
                            b.modifiers = 0
                        }
                        onChange(b)
                    }
                    .disabled(!binding.linked && trigger.flags.isEmpty)
                }
                Button("Raccourci par défaut") { onChange(nil) }
                Button("Aucun raccourci") { onChange(.none) }
            } label: {
                Image(systemName: "ellipsis.circle")
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
        }
        .onDisappear(perform: stop)
    }

    private func toggle() { recording ? stop() : start() }

    private func start() {
        recording = true
        message = nil
        HotkeyMonitor.isRecordingShortcut = true
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown]) { e in
            handle(e)
            return nil
        }
    }

    private func stop() {
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
        recording = false
        HotkeyMonitor.isRecordingShortcut = false
    }

    private func handle(_ e: NSEvent) {
        let code = Int(e.keyCode)
        var flags = e.modifierFlags.intersection(Shortcut.relevant)
        if Shortcut.isFunctionKey(code) || (123...126).contains(code) { flags.remove(.function) }
        let raw = UInt64(e.modifierFlags.rawValue)
        let name = Shortcut.name(forKeyCode: code, characters: e.charactersIgnoringModifiers)
        let alone = Self.standalone.contains(code) || Shortcut.isFunctionKey(code)

        let new: KeyBinding
        if flags.isEmpty {
            if alone {
                // Une touche comme ↩ ou Échap seule n'est permise que dans un contexte limité (bulle visible…).
                guard command.scope != .global || Shortcut.isFunctionKey(code) else {
                    message = "Seule, cette touche bloquerait ta frappe partout : ajoute ⌘, ⌥, ⌃ ou ⇧."
                    return
                }
                new = .plain(code, name)
            } else {
                guard !trigger.flags.isEmpty else {
                    message = "Ajoute ⌘, ⌥, ⌃ ou ⇧ (ton déclencheur n'en a pas)."
                    return
                }
                new = .linked(code, name)   // déclencheur + touche
            }
        } else if flags == trigger.flags.subtracting(.function) && sideMatches(raw) {
            new = .linked(code, name)
        } else {
            new = KeyBinding(linked: false, keyCode: code, modifiers: flags.rawValue, keyName: name)
        }
        onChange(new)
        stop()
    }

    /// Le côté (gauche / droite) de la touche modificatrice correspond-il à celui du déclencheur ?
    private func sideMatches(_ raw: UInt64) -> Bool {
        guard trigger.isSingleModifier, let key = trigger.modifierKeyCode, let bit = Shortcut.sideBits[key] else { return true }
        return raw & bit != 0
    }
}

private struct SmallKeycap: View {
    var text: String

    var body: some View {
        Text(text)
            .font(.system(size: 11.5, weight: .semibold, design: .rounded))
            .padding(.horizontal, 6)
            .frame(minWidth: 22, minHeight: 20)
            .background(RoundedRectangle(cornerRadius: 5, style: .continuous)
                .fill(Color(nsColor: .controlBackgroundColor))
                .shadow(color: .black.opacity(0.16), radius: 0.5, y: 1))
            .overlay(RoundedRectangle(cornerRadius: 5, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.12), lineWidth: 0.5))
    }
}
