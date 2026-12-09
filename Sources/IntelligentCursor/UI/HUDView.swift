import SwiftUI

struct HUDActions {
    var submit: (String) -> Void
    var close: () -> Void
    var copy: () -> Void
    var insert: () -> Void
    var quick: (QuickAction) -> Void
    var newConversation: () -> Void
    var toggleAgent: () -> Void
    var toggleHumanize: () -> Void
    var approve: (AgentRunner.Decision) -> Void
    var attach: ([URL]) -> Void
    var pickAttachments: () -> Void
    var removeAttachment: (Attachment) -> Void
    var pauseAgent: () -> Void
    var stopAgent: () -> Void
}

/// Dimensions : normales, ou réduites en mode discret.
struct HUDMetrics {
    let width: CGFloat
    let barHeight: CGFloat
    let barInset: CGFloat
    let orb: CGFloat
    let font: CGFloat
    let cardPadding: CGFloat
    let radius: CGFloat
    let maxAnswerHeight: CGFloat

    static let normal = HUDMetrics(width: 440, barHeight: 48, barInset: 13, orb: 22, font: 14.5,
                                   cardPadding: 18, radius: 22, maxAnswerHeight: 360)
    static let discreet = HUDMetrics(width: 320, barHeight: 36, barInset: 10, orb: 9, font: 13,
                                     cardPadding: 12, radius: 14, maxAnswerHeight: 200)

    @MainActor static func `for`(_ state: AppState) -> HUDMetrics { state.discreet ? .discreet : .normal }
}

/// Tout ce qui s'affiche près du curseur (en bas à droite par défaut, de l'autre côté près des bords).
struct HUDView: View {
    @ObservedObject var state: AppState
    var actions: HUDActions
    var onContentRect: (CGRect) -> Void
    @Namespace private var ns
    @AppStorage(PrefKey.discreetVisibility) private var visibility = DiscreetVisibility.semiVisible.rawValue

    private var hAlign: HorizontalAlignment { state.growsLeft ? .trailing : .leading }
    private var vAlign: VerticalAlignment { state.growsUp ? .bottom : .top }
    private var corner: Alignment { Alignment(horizontal: hAlign, vertical: vAlign) }
    private var cornerPoint: UnitPoint {
        UnitPoint(x: state.growsLeft ? 1 : 0, y: state.growsUp ? 1 : 0)
    }

    var body: some View {
        // Écart de fusion plus petit que l'écart entre la barre et la carte : chaque panneau garde sa forme
        // (sinon ils fondent en une seule goutte qui se déforme à chaque changement de taille de la carte).
        GlassGroup(spacing: 2) {
            VStack(alignment: hAlign, spacing: state.discreet ? 6 : 10) {
                if state.growsUp {
                    card
                    head
                } else {
                    head
                    card
                }
            }
            .fixedSize(horizontal: false, vertical: true)
            // Zone réellement occupée : sert à décider si un clic est « dans » la bulle.
            .onGeometryChange(for: CGRect.self) { g in g.frame(in: .named("hud")) } action: { r in
                onContentRect(r)
            }
            .padding(cursorGap)
        }
        .environment(\.discreetLevel, state.discreet ? (DiscreetVisibility(rawValue: visibility) ?? .semiVisible) : nil)
        .padding(OverlayController.inset)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: corner)
        .coordinateSpace(name: "hud")
        // Fichiers ou dossiers glissés sur la bulle : joints à la prochaine question.
        .dropDestination(for: URL.self) { urls, _ in
            let files = urls.filter(\.isFileURL)
            guard state.canType, !files.isEmpty else { return false }
            actions.attach(files)
            return true
        }
        .animation(.spring(response: 0.46, dampingFraction: 0.8), value: state.phase)
        .animation(.spring(response: 0.4, dampingFraction: 0.86), value: state.isStreaming)
        .animation(.spring(response: 0.35, dampingFraction: 0.86), value: state.pendingApproval)
        .animation(.easeOut(duration: 0.2), value: state.agentSteps)
        .animation(.easeOut(duration: 0.18), value: state.typed.isEmpty)
    }

    /// Petit écart avec la pointe de la souris, pour que le curseur ne recouvre jamais la bulle.
    private var cursorGap: EdgeInsets {
        EdgeInsets(top: state.growsUp ? 0 : 20, leading: state.growsLeft ? 0 : 14,
                   bottom: state.growsUp ? 20 : 0, trailing: state.growsLeft ? 14 : 0)
    }

    @ViewBuilder
    private var head: some View {
        if state.growsUp { chips }
        if state.phase == .listening {
            ListeningPill(state: state, ns: ns)
                .transition(.scale(scale: 0.6, anchor: cornerPoint).combined(with: .opacity))
        } else if state.phase.isOpen {
            ChatBar(state: state, actions: actions, mirrored: state.growsLeft, ns: ns)
                .transition(.scale(scale: 0.6, anchor: cornerPoint).combined(with: .opacity))
        }
        if !state.growsUp { chips }
    }

    /// Pièces jointes de la prochaine question.
    @ViewBuilder
    private var chips: some View {
        if !state.attachments.isEmpty && (state.phase == .listening || state.canType) {
            AttachmentChips(state: state, actions: actions, alignment: hAlign)
                .transition(.opacity.combined(with: .scale(scale: 0.96, anchor: cornerPoint)))
        }
    }

    @ViewBuilder
    private var card: some View {
        if state.canType && state.typed.hasPrefix("/") && !state.discreet {
            CommandHint(typed: state.typed, alignment: hAlign)
                .transition(.opacity.combined(with: .scale(scale: 0.96, anchor: cornerPoint)))
        } else if state.phase == .typing && state.typed.isEmpty && !state.agentArmed && !state.discreet && state.attachments.isEmpty {
            QuickActionsRow(state: state, actions: actions, alignment: hAlign)
                .transition(.opacity.combined(with: .scale(scale: 0.96, anchor: cornerPoint)))
        } else if state.phase.showsCard {
            AnswerCard(state: state, actions: actions)
                .transition(.asymmetric(
                    insertion: .scale(scale: 0.94, anchor: cornerPoint).combined(with: .opacity),
                    removal: .opacity))
        }
    }
}

/// Aide des commandes « / » tapées dans la barre.
struct CommandHint: View {
    var typed: String
    var alignment: HorizontalAlignment

    var body: some View {
        let known = BackgroundAgent.command(typed) != nil || "/bg".hasPrefix(typed.lowercased())
        HStack(spacing: 7) {
            Image(systemName: known ? "moon.zzz" : "questionmark.circle")
                .foregroundStyle(Palette.accent)
            Text(known ? "/bg tâche : l'agent la fait en arrière-plan (commandes, fichiers, web), sans toucher à ta souris ni à ton écran. Tu continues ce que tu fais."
                       : "Commande inconnue. /bg tâche : l'agent la fait en arrière-plan.")
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .font(.system(size: 11.5, weight: .medium))
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .frame(width: HUDMetrics.normal.width, alignment: .leading)
        .glass(RoundedRectangle(cornerRadius: 14, style: .continuous), shadow: false)
    }
}

// MARK: - Écoute

struct ListeningPill: View {
    @ObservedObject var state: AppState
    var ns: Namespace.ID

    var body: some View {
        HStack(spacing: state.discreet ? 7 : 10) {
            Circle()
                .fill(state.agentArmed ? Palette.accent : Color.red)
                .frame(width: state.discreet ? 6 : 7, height: state.discreet ? 6 : 7)
            if state.discreet {
                Waveform(levels: Array(state.levels.suffix(8)))
                    .scaleEffect(0.7)
            } else if state.transcript.isEmpty {
                Waveform(levels: state.levels)
            } else {
                Text(state.transcript)
                    .font(.system(size: 13.5, weight: .medium))
                    .lineLimit(2)
                    .frame(maxWidth: 300, alignment: .leading)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if state.agentArmed && !state.discreet {
                Image(systemName: "cursorarrow.click.2")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(Palette.accent)
                    .help("Mode Agent : je ferai la tâche moi-même")
            }
        }
        .padding(.horizontal, state.discreet ? 10 : 14)
        .padding(.vertical, state.discreet ? 6 : 10)
        .fixedSize()
        .glass(Capsule(), id: "shell", in: ns)
    }
}

// MARK: - Barre de chat

struct ChatBar: View {
    @ObservedObject var state: AppState
    var actions: HUDActions
    var mirrored: Bool
    var ns: Namespace.ID
    @FocusState private var focused: Bool

    private var m: HUDMetrics { .for(state) }

    var body: some View {
        HStack(spacing: state.discreet ? 8 : 10) {
            if mirrored { trailing; field; leading } else { leading; field; trailing }
        }
        .padding(.horizontal, m.barInset)
        // Une ligne : même hauteur qu'avant ; plusieurs lignes : la barre grandit (coins gardés).
        .padding(.vertical, (m.barHeight - (state.discreet ? 22 : 28)) / 2)
        .frame(width: m.width)
        .frame(minHeight: m.barHeight)
        .glass(RoundedRectangle(cornerRadius: m.barHeight / 2, style: .continuous), id: "shell", in: ns)
        .onAppear { if state.phase == .typing { focusSoon() } }
        .onChange(of: state.focusField) { _, _ in focusSoon() }
    }

    @ViewBuilder
    private var leading: some View {
        if state.discreet {
            Circle()
                .fill(LinearGradient(colors: [Palette.aurora[0], Palette.aurora[1]], startPoint: .top, endPoint: .bottom))
                .frame(width: m.orb, height: m.orb)
                .opacity(state.phase == .thinking || state.isStreaming ? 0.35 : 0.75)
        } else {
            Orb(size: m.orb, speed: state.phase == .thinking || state.agentRunning ? 1.2 : (state.isStreaming ? 0.6 : 0.18))
        }
    }

    @ViewBuilder
    private var field: some View {
        ZStack(alignment: .leading) {
            if state.canType {
                TextField(placeholder, text: $state.typed, axis: .vertical)
                    .textFieldStyle(.plain)
                    .font(.system(size: m.font))
                    .lineLimit(1...6)
                    .focused($focused)
                    // ↩ envoie ; ⇧↩ ou ⌥↩ va à la ligne (au point d'insertion).
                    .onKeyPress(.return, phases: .down) { press in
                        if press.modifiers.contains(.shift) || press.modifiers.contains(.option) {
                            NSApp.sendAction(#selector(NSResponder.insertNewlineIgnoringFieldEditor(_:)), to: nil, from: nil)
                        } else {
                            send()
                        }
                        return .handled
                    }
                    .onSubmit(send)
                    .help("↩ pour envoyer · ⇧↩ pour aller à la ligne · /bg tâche pour la faire en arrière-plan")
            } else {
                Text(state.question)
                    .font(.system(size: m.font))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.head)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder
    private var trailing: some View {
        HStack(spacing: 6) {
            if state.privateMode && !state.discreet {
                Image(systemName: "eye.slash")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.tertiary)
                    .help("Mode privé : rien n'est enregistré")
            }
            if state.canType {
                if !state.discreet && !state.agentPaused { attachButton }
                if !state.discreet && !state.agentPaused { humanizeToggle }
                agentToggle
                sendButton
            } else {
                Spinner(size: state.discreet ? 12 : 14)
                    .frame(width: 26, height: 26)
            }
        }
    }

    private var attachButton: some View {
        Button(action: actions.pickAttachments) {
            Image(systemName: "paperclip")
                .font(.system(size: 11.5, weight: .semibold))
                .foregroundStyle(Color.secondary.opacity(0.7))
                .frame(width: 26, height: 26)
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .help("Joindre des fichiers ou un dossier (ou glisse-les sur la bulle)")
    }

    private var humanizeToggle: some View {
        Button(action: actions.toggleHumanize) {
            Image(systemName: "scribble")
                .font(.system(size: 11.5, weight: .semibold))
                .foregroundStyle(state.humanize ? Palette.accent : Color.secondary.opacity(0.7))
                .frame(width: 26, height: 26)
                .background(Circle().fill(state.humanize ? Palette.accent.opacity(0.16) : .clear))
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .help(state.humanize ? "Humanize activé : réponses courtes et naturelles, écrites comme par quelqu'un"
                             : "Activer Humanize (réponses courtes, naturelles, un peu approximatives)")
    }

    private var agentToggle: some View {
        Button(action: actions.toggleAgent) {
            Image(systemName: "cursorarrow.click.2")
                .font(.system(size: state.discreet ? 10 : 11.5, weight: .semibold))
                .foregroundStyle(state.agentArmed ? Palette.accent : Color.secondary.opacity(0.7))
                .frame(width: state.discreet ? 22 : 26, height: state.discreet ? 22 : 26)
                .background(Circle().fill(state.agentArmed ? Palette.accent.opacity(0.16) : .clear))
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .help(state.agentArmed ? "Mode Agent activé : je ferai la tâche avec ta souris et ton clavier"
                               : "Activer le mode Agent")
    }

    private var sendButton: some View {
        let empty = state.typed.trimmingCharacters(in: .whitespaces).isEmpty && !state.agentPaused
        let size: CGFloat = state.discreet ? 22 : 28
        return Button(action: send) {
            Image(systemName: "arrow.up")
                .font(.system(size: state.discreet ? 10 : 12, weight: .bold))
                .foregroundStyle(empty ? AnyShapeStyle(.tertiary) : state.discreet ? AnyShapeStyle(.primary) : AnyShapeStyle(.white))
                .frame(width: size, height: size)
                .background(
                    Circle().fill(empty
                        ? AnyShapeStyle(Color.primary.opacity(state.discreet ? 0.05 : 0.08))
                        : state.discreet ? AnyShapeStyle(Color.primary.opacity(0.14))
                        : AnyShapeStyle(LinearGradient(colors: [Palette.aurora[0], Palette.aurora[1]],
                                                       startPoint: .topLeading, endPoint: .bottomTrailing)))
                )
        }
        .buttonStyle(.plain)
        .disabled(empty)
        .animation(.easeOut(duration: 0.15), value: empty)
    }

    private var placeholder: String {
        if state.agentPaused { return "En pause · une précision ? (↩ pour reprendre)" }
        if state.agentArmed && state.agentCanResume { return "Nouvelle consigne pour l'agent (il garde le contexte)…" }
        if state.agentArmed { return "Que dois-je faire ?" }
        if state.phase == .answering && !state.bubbleClickable { return "⌥-clic ici pour une question de suivi…" }
        return state.phase == .answering || state.followUp ? "Question de suivi…" : "Demande-moi ce que tu vois…"
    }

    private func send() {
        let q = state.typed.trimmingCharacters(in: .whitespacesAndNewlines)
        // En pause, ↩ sans texte reprend simplement la tâche.
        guard !q.isEmpty || state.agentPaused else { return }
        actions.submit(q)
    }

    private func focusSoon() {
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) { focused = true }
    }
}

// MARK: - Réponse

struct AnswerCard: View {
    @ObservedObject var state: AppState
    var actions: HUDActions
    @State private var copied = false

    private var m: HUDMetrics { .for(state) }

    var body: some View {
        VStack(alignment: .leading, spacing: state.discreet ? 8 : 12) {
            if !state.question.isEmpty && state.canType && !state.discreet {
                Text(state.question)
                    .font(.system(size: 12, weight: .medium))
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
            }
            if state.isAgentTask { agentLog }
            content
            if let approval = state.pendingApproval { ApprovalBar(text: approval, actions: actions) }
            if state.canType && !state.discreet { footer }
        }
        .padding(.horizontal, m.cardPadding)
        .padding(.vertical, state.discreet ? 10 : 16)
        .frame(width: m.width, alignment: .leading)
        .glass(radius: m.radius)
        .onChange(of: state.copyFlash) { _, _ in
            copied = true
            Task { try? await Task.sleep(for: .seconds(1.2)); copied = false }
        }
    }

    @ViewBuilder
    private var content: some View {
        switch state.phase {
        case .thinking:
            ShimmerText(text: state.activity ?? (state.isAgentTask ? "Je prépare la tâche…"
                        : (state.frameCount > 1 ? "J'analyse \(state.frameCount) captures…" : "J'analyse ton écran…")))
        case .error:
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
                Text(state.errorMessage ?? "Erreur inconnue")
                    .font(.system(size: 13.5))
                    .fixedSize(horizontal: false, vertical: true)
            }
        case .answering where state.agentPaused:
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Image(systemName: "pause.circle.fill").foregroundStyle(Palette.accent)
                Text("Tu as la main. Écris une précision si tu veux, puis ↩" +
                     (Command.pauseAgent.shortcutLabel.map { " ou \($0)" } ?? "") + " pour reprendre.")
                    .font(.system(size: 12.5))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        case .answering where state.agentRunning:
            if !state.narration.isEmpty {
                Text(state.narration)
                    .font(.system(size: 12.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(3)
                    .fixedSize(horizontal: false, vertical: true)
            }
        case .answering where state.answer.isEmpty && state.finalAnswer == nil && state.pointCount > 0:
            Label("Regarde à l'écran", systemImage: "cursorarrow.motionlines")
                .font(.system(size: 13.5, weight: .medium))
                .foregroundStyle(.secondary)
        default:
            // Hauteur ajustée au texte ; défilement seulement au-delà de la hauteur maximale.
            ViewThatFits(in: .vertical) {
                answerBody
                ScrollView(.vertical, showsIndicators: false) { answerBody }
            }
            .frame(maxHeight: m.maxAnswerHeight)
        }
    }

    private var answerBody: some View {
        VStack(alignment: .leading, spacing: 10) {
            if let final = state.finalAnswer {
                FinalAnswerField(text: final, discreet: state.discreet, flash: state.copyFlash,
                                 ready: !state.isStreaming, copy: actions.copy)
            }
            if !state.answer.isEmpty {
                MarkdownText(text: state.answer, size: state.discreet ? 12.5 : 13.5)
            }
            if let activity = state.activity, state.isStreaming {
                ShimmerText(text: activity)
            }
            if let note = state.note {
                Text(note).font(.system(size: 11)).foregroundStyle(.secondary)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    /// Dernières actions de l'agent.
    private var agentLog: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                Image(systemName: "cursorarrow.click.2").foregroundStyle(Palette.accent)
                Text((state.agentPaused ? "En pause · " : state.agentRunning ? "Agent · " : "Tâche terminée · ")
                     + "\(state.agentSteps.count) action\(state.agentSteps.count > 1 ? "s" : "")")
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundStyle(.secondary)
                if state.agentAuto && state.agentRunning {
                    Text("AUTO")
                        .font(.system(size: 9.5, weight: .bold, design: .rounded))
                        .foregroundStyle(Palette.accent)
                        .padding(.horizontal, 5)
                        .padding(.vertical, 1.5)
                        .background(Capsule().fill(Palette.accent.opacity(0.14)))
                        .help("Mode automatique : l'agent agit sans demander. " + (Command.closeBubble.shortcutLabel.map { "\($0) pour l'arrêter." } ?? ""))
                }
                Spacer()
                if state.agentRunning || state.agentCanResume {
                    Button(state.agentPaused ? "Reprendre" : state.agentRunning ? "Pause" : "Relancer") { actions.pauseAgent() }
                        .buttonStyle(.plain)
                        .font(.system(size: 11.5, weight: .semibold))
                        .foregroundStyle(Palette.accent)
                        .help((state.agentPaused ? "Reprendre la tâche" : state.agentRunning ? "Mettre en pause : tu reprends la main"
                               : "Relancer l'agent avec toute la conversation") + (Command.pauseAgent.shortcutLabel.map { " (\($0))" } ?? ""))
                }
                if state.agentRunning {
                    Button("Arrêter") { actions.stopAgent() }
                        .buttonStyle(.plain)
                        .font(.system(size: 11.5, weight: .semibold))
                        .foregroundStyle(.red)
                        .help(Command.stopAgent.helpText + " — la conversation est gardée pour le relancer")
                }
            }
            if !state.discreet {
                ForEach(Array(state.agentSteps.suffix(4).enumerated()), id: \.element.id) { i, step in
                    let isLast = i == min(state.agentSteps.count, 4) - 1
                    HStack(spacing: 8) {
                        Image(systemName: step.symbol)
                            .font(.system(size: 11))
                            .frame(width: 16)
                            .foregroundStyle(isLast && state.agentRunning ? Palette.accent : .secondary)
                        Text(step.text)
                            .font(.system(size: 12.5))
                            .foregroundStyle(isLast && state.agentRunning ? .primary : .secondary)
                            .lineLimit(1)
                    }
                    .transition(.move(edge: .bottom).combined(with: .opacity))
                }
            }
        }
    }

    private var footer: some View {
        HStack(spacing: 4) {
            Text([state.modelName, state.frameCount > 0 && !state.isAgentTask
                    ? "\(state.frameCount) capture\(state.frameCount > 1 ? "s" : "")" : nil,
                  state.sentAttachments > 0 ? "\(state.sentAttachments) pièce\(state.sentAttachments > 1 ? "s" : "") jointe\(state.sentAttachments > 1 ? "s" : "")" : nil,
                  state.privateMode ? "privé" : nil, state.humanize ? "humanize" : nil]
                    .compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · "))
                .font(.system(size: 11))
                .foregroundStyle(.tertiary)
            if !state.bubbleClickable {
                Text("· ⌥ pour cliquer")
                    .font(.system(size: 11))
                    .foregroundStyle(.tertiary)
                    .help("La bulle laisse passer la souris : maintiens ⌥ pour cliquer dessus.")
            }
            Spacer()
            if state.phase == .answering && !state.isAgentTask {
                IconButton(symbol: "text.insert", help: Command.insertAnswer.helpText,
                           action: actions.insert)
                IconButton(symbol: copied ? "checkmark" : "square.on.square", help: Command.copyAnswer.helpText) {
                    actions.copy()
                }
            }
            IconButton(symbol: "arrow.counterclockwise", help: Command.newConversation.helpText, action: actions.newConversation)
            IconButton(symbol: "xmark", help: Command.closeBubble.helpText, action: actions.close)
        }
    }
}

/// Confirmation d'une action de l'agent.
struct ApprovalBar: View {
    var text: String
    var actions: HUDActions

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                Image(systemName: "hand.raised.fill").foregroundStyle(.orange)
                Text(text)
                    .font(.system(size: 13, weight: .medium))
                    .lineLimit(8) // une commande à approuver doit rester lisible
                    .fixedSize(horizontal: false, vertical: true)
                    .help(text)
            }
            HStack(spacing: 8) {
                Button("Arrêter") { actions.approve(.stop) }
                    .controlSize(.small)
                Spacer()
                Menu("Tout autoriser") {
                    Button("Pour cette tâche") { actions.approve(.allowAll) }
                    Button("Toujours (mode automatique)") { actions.approve(.always) }
                } primaryAction: {
                    actions.approve(.allowAll)
                }
                .menuStyle(.button)
                .controlSize(.small)
                .fixedSize()
                .help("Clic : pour cette tâche · Flèche : toujours, sans plus jamais demander")
                Button(Command.approveAction.shortcutLabel.map { "Autoriser  \($0)" } ?? "Autoriser") { actions.approve(.allow) }
                    .controlSize(.small)
                    .buttonStyle(.borderedProminent)
            }
        }
        .padding(12)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color.orange.opacity(0.1)))
        .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(Color.orange.opacity(0.3)))
    }
}

// MARK: - Réponse pure

/// La réponse seule, dans un champ sélectionnable et copiable (raccourci « Copier la réponse »).
struct FinalAnswerField: View {
    var text: String
    var discreet: Bool
    var flash: Int
    var ready: Bool
    var copy: () -> Void
    @State private var pulse = false

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            Text(text)
                .font(.system(size: discreet ? 13 : 15, weight: .semibold))
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
                .fixedSize(horizontal: false, vertical: true)
            if ready {
                Button(action: copy) {
                    HStack(spacing: 4) {
                        Image(systemName: pulse ? "checkmark" : "doc.on.doc")
                        if !discreet { Text(pulse ? "Copié" : (Command.copyAnswer.shortcutLabel ?? "Copier")) }
                    }
                    .font(.system(size: 10.5, weight: .semibold))
                    .foregroundStyle(pulse ? Color.green : Palette.accent)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 4)
                    .background(Capsule().fill((pulse ? Color.green : Palette.accent).opacity(0.13)))
                }
                .buttonStyle(.plain)
                .help(Command.copyAnswer.helpText)
            }
        }
        .padding(.horizontal, discreet ? 9 : 12)
        .padding(.vertical, discreet ? 7 : 10)
        .background(RoundedRectangle(cornerRadius: discreet ? 9 : 12, style: .continuous)
            .fill(discreet ? Color.primary.opacity(pulse ? 0.1 : 0.04) : Palette.accent.opacity(pulse ? 0.16 : 0.08)))
        .overlay(RoundedRectangle(cornerRadius: discreet ? 9 : 12, style: .continuous)
            .strokeBorder(discreet ? Color.primary.opacity(0.1) : Palette.accent.opacity(0.35), lineWidth: discreet ? 0.6 : 1))
        .animation(.easeOut(duration: 0.2), value: pulse)
        .onChange(of: flash) { _, _ in
            pulse = true
            Task { try? await Task.sleep(for: .seconds(1.2)); pulse = false }
        }
    }
}

// MARK: - Actions rapides

struct QuickActionsRow: View {
    @ObservedObject var state: AppState
    var actions: HUDActions
    var alignment: HorizontalAlignment

    var body: some View {
        VStack(alignment: alignment, spacing: 7) {
            if let sel = state.selection {
                HStack(spacing: 5) {
                    Image(systemName: "text.quote")
                    Text("« \(sel.replacingOccurrences(of: "\n", with: " ").prefix(48))\(sel.count > 48 ? "…" : "") »")
                        .lineLimit(1)
                }
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
                .padding(.horizontal, 10)
                .padding(.vertical, 5)
                .glass(Capsule(), shadow: false)
                .help("Texte sélectionné : il sera joint à ta question.")
            }
            HStack(spacing: 6) {
                ForEach(QuickAction.allCases) { a in
                    Button { actions.quick(a) } label: {
                        Label(a.title, systemImage: a.symbol)
                            .font(.system(size: 12, weight: .medium))
                            .padding(.horizontal, 11)
                            .padding(.vertical, 6)
                            .contentShape(Capsule())
                    }
                    .buttonStyle(.plain)
                    .glass(Capsule(), shadow: false)
                    .help(state.selection != nil ? "\(a.title) la sélection" : "\(a.title) ce qui est sous le curseur")
                }
            }
        }
        .fixedSize()
    }
}

// MARK: - Pièces jointes

struct AttachmentChips: View {
    @ObservedObject var state: AppState
    var actions: HUDActions
    var alignment: HorizontalAlignment

    var body: some View {
        // Quelques puces par ligne, alignées du côté du curseur.
        let rows = stride(from: 0, to: state.attachments.count, by: 3).map { Array(state.attachments[$0..<min($0 + 3, state.attachments.count)]) }
        VStack(alignment: alignment, spacing: 6) {
            ForEach(rows.indices, id: \.self) { i in
                HStack(spacing: 6) {
                    ForEach(rows[i]) { a in chip(a) }
                }
            }
        }
        .frame(maxWidth: HUDMetrics.for(state).width, alignment: Alignment(horizontal: alignment, vertical: .center))
    }

    private func chip(_ a: Attachment) -> some View {
        HStack(spacing: 6) {
            Image(systemName: a.symbol)
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(Palette.accent)
            Text(a.name)
                .font(.system(size: 11.5, weight: .medium))
                .lineLimit(1)
                .truncationMode(.middle)
                .frame(maxWidth: 120)
            Button { actions.removeAttachment(a) } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 8.5, weight: .bold))
                    .foregroundStyle(.tertiary)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("Retirer")
        }
        .padding(.leading, 10)
        .padding(.trailing, 9)
        .padding(.vertical, 5)
        .fixedSize()
        .glass(Capsule())
        .help(a.url.path)
    }
}
