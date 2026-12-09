import AppKit

/// Orchestration : raccourci → capture(s) d'écran + voix/texte → Claude → bulle + pointeur + voix.
@MainActor
final class Assistant {
    let state: AppState
    private(set) var overlay: OverlayController!
    let pointer = PointerController()
    var openSettings: () -> Void = {}

    private let speech = SpeechRecognizer()
    private let speaker = Speaker()
    private let client = ClaudeClient()

    private var target: ScreenTarget?
    private var captureTasks: [Task<CapturedFrame?, Never>] = []
    private var frameTimer: Timer?
    private var streamTask: Task<Void, Never>?

    /// Historique de la conversation (ajout seulement), pour les questions de suivi.
    private var history: [[String: Any]] = []
    /// Même chose pour les autres fournisseurs (format Chat Completions, sans les captures des tours précédents).
    private var compatHistory: [[String: Any]] = []
    private var lastExchange = Date.distantPast
    private static let followUpWindow: TimeInterval = 180
    private static let maxTurns = 6
    /// Conversation en cours : relie ses échanges dans l'historique (pour la reprendre plus tard).
    private var conversationID = UUID()

    private var rawAnswer = ""
    private var selectionTask: Task<String?, Never>?
    private var lastSentSelection: String?
    private var tapInFlight = false
    private var pendingSeparator = false
    /// Conteneur des outils serveur, gardé pour toute la conversation.
    private var container: String?
    private var pointsHandled = 0
    private var lastFrame: CapturedFrame?
    private var approvalContinuation: CheckedContinuation<AgentRunner.Decision, Never>?
    private var autoHideGeneration = 0
    /// Agent de la dernière tâche (gardé pour la relancer) et pause en cours.
    private var agentRunner: AgentRunner?
    private var pauseRequested = false
    private var resumeContinuation: CheckedContinuation<String?, Never>?

    init(state: AppState) {
        self.state = state
        overlay = OverlayController(state: state, actions: HUDActions(
            submit: { [weak self] q in self?.submitTyped(q) },
            close: { [weak self] in self?.dismiss() },
            copy: { [weak self] in self?.copyAnswer() },
            insert: { [weak self] in self?.insertAnswer() },
            quick: { [weak self] a in self?.quick(a) },
            newConversation: { [weak self] in self?.newConversation() },
            toggleAgent: { [weak self] in self?.toggleAgent() },
            toggleHumanize: { [weak self] in self?.toggleHumanize() },
            approve: { [weak self] d in self?.approve(d) },
            attach: { [weak self] urls in self?.attach(urls) },
            pickAttachments: { [weak self] in self?.pickAttachments() },
            removeAttachment: { [weak self] a in self?.state.attachments.removeAll { $0 == a } },
            pauseAgent: { [weak self] in self?.pauseOrResumeAgent() },
            stopAgent: { [weak self] in self?.stopAgent() }
        ))
        // Limite d'appels atteinte : la bulle affiche l'attente.
        RateLimiter.onWait = { [weak self] s in
            guard let self, self.state.phase == .thinking || self.state.isStreaming || self.state.agentRunning else { return }
            self.state.activity = s.map { "Limite d'appels atteinte · reprise dans \(RateLimiter.format($0))…" }
        }
        speech.onPartial = { [weak self] t in self?.state.transcript = t }
        speech.onLevel = { [weak self] l in self?.state.push(level: l) }
    }

    private var hasConversation: Bool {
        !Prefs.privateMode && !activeHistory.isEmpty && Date().timeIntervalSince(lastExchange) < Self.followUpWindow
            && activeHistory.count < Self.maxTurns * 2
    }

    private var activeHistory: [[String: Any]] {
        Provider.current == .anthropic ? history : compatHistory
    }

    // MARK: - Déclencheurs

    /// Raccourci maintenu : le curseur devient verre, suit la souris, écoute et filme.
    func holdStarted() {
        // Pendant une tâche de l'agent, le raccourci ne l'interrompt pas (Échap ou « Arrêter » pour ça).
        guard !state.agentRunning else { return }
        guard preflight() else { return }
        ClaudeClient.warmUp()
        interrupt()
        let files = finderFiles()
        state.reset(to: .listening)
        state.followUp = hasConversation
        state.addAttachments(files)
        let allowCopy = !overlay.panel.isKeyWindow
        selectionTask = Task { await SelectionReader.read(allowCopy: allowCopy) }
        Task { [weak self] in
            let sel = await self?.selectionTask?.value
            guard let self, self.state.phase == .listening else { return }
            self.state.selection = sel
        }
        overlay.present(following: true, interactive: false)
        startCapturing(video: Prefs.videoMode)

        Task {
            if !SpeechRecognizer.hasPermissions {
                guard await SpeechRecognizer.requestPermissions() else {
                    stopCapturing()
                    show(error: "Autorise le micro et la reconnaissance vocale dans Réglages Système › Confidentialité. En attendant, utilise l'appui bref pour écrire.")
                    return
                }
            }
            guard state.phase == .listening else { return }
            do {
                try speech.start(locale: Prefs.language)
            } catch {
                stopCapturing()
                show(error: error.localizedDescription)
            }
        }
    }

    func holdEnded() {
        guard state.phase == .listening else { return }
        stopCapturing()
        Task {
            let text = await speech.stop()
            let sel = await selectionTask?.value
            guard state.phase == .listening else { return }
            state.selection = sel
            if text.isEmpty {
                // Rien entendu : du texte surligné est envoyé tout de suite, sinon la barre de chat s'ouvre.
                if !askSelectionIfAny() { openBar() }
            } else {
                ask(text)
            }
        }
    }

    func holdCancelled() {
        guard state.phase == .listening else { return }
        speech.cancel()
        dismiss()
    }

    /// Appui bref (ou double appui) : la barre de chat s'ouvre à côté du curseur.
    func tapped() {
        // Agent en pause : le double appui donne le clavier à la bulle pour écrire une précision.
        if state.agentPaused { overlay.open(key: true); state.focusField += 1; return }
        guard !tapInFlight, !state.agentRunning else { return }
        tapInFlight = true
        let bubbleOpen = state.canType && state.typed.isEmpty && state.phase != .error
        let allowCopy = !overlay.panel.isKeyWindow
        let files = overlay.panel.isKeyWindow ? [] : finderFiles()
        Task {
            defer { tapInFlight = false }
            let sel = Prefs.autoSendSelection && !Prefs.agentMode && files.isEmpty ? await SelectionReader.read(allowCopy: allowCopy) : nil
            // Bulle ouverte : un nouveau surlignage est envoyé ; sinon le double appui ferme la bulle.
            if bubbleOpen && files.isEmpty && (sel == nil || sel == lastSentSelection) { dismiss(); return }
            openFromTap(selection: sel, files: files)
        }
    }

    private func openFromTap(selection: String?, files: [URL]) {
        guard preflight() else { return }
        ClaudeClient.warmUp()
        interrupt()
        state.reset(to: .typing)
        state.followUp = hasConversation
        state.selection = selection
        state.addAttachments(files)
        startCapturing(video: false)
        // Du texte est surligné : appel immédiat à Claude, sans prendre le clavier de la page.
        if Prefs.autoSendSelection, !state.agentArmed, state.selection != nil {
            overlay.present(following: false, interactive: true, key: false)
            _ = askSelectionIfAny()
            return
        }
        overlay.present(following: false, interactive: true, key: true)
        state.focusField += 1
    }

    /// Envoie directement le texte surligné. Renvoie false s'il n'y en a pas (ou si l'option est coupée).
    private func askSelectionIfAny() -> Bool {
        guard Prefs.autoSendSelection, !state.agentArmed, let sel = state.selection else { return false }
        let flat = sel.replacingOccurrences(of: "\n", with: " ")
        log.notice("Sélection envoyée directement (\(sel.count, privacy: .public) caractères)")
        lastSentSelection = sel
        ask(Self.selectionPrompt, display: "« \(flat.prefix(70))\(flat.count > 70 ? "…" : "") »", forceQuestion: true)
        return true
    }

    static let selectionPrompt = """
    Réponds au texte sélectionné : si c'est une question, un exercice ou un énoncé, donne la réponse ; \
    si c'est une consigne, fais-la ; sinon, explique-le brièvement. Réponds dans la langue du texte sélectionné.
    """

    private func openBar() {
        state.phase = .typing
        overlay.open(key: true)
        state.focusField += 1
    }

    func submitTyped(_ q: String, display: String? = nil, forceQuestion: Bool = false) {
        if state.agentPaused {
            state.typed = ""
            resumeAgent(note: q)
            return
        }
        if captureTasks.isEmpty {
            // Question de suivi : nouvelle capture de l'écran (la bulle n'y apparaît pas).
            target = ScreenTarget.underMouse()
            captureFrame()
        }
        state.typed = ""
        ask(q, display: display, forceQuestion: forceQuestion)
    }

    /// Raccourci d'action rapide : sur le texte surligné (sinon ce qui est sous le curseur), réponse immédiate.
    func quickFromHotkey(_ a: QuickAction) {
        guard !tapInFlight, !state.agentRunning else { return }
        tapInFlight = true
        let allowCopy = !overlay.panel.isKeyWindow
        Task {
            defer { tapInFlight = false }
            let sel = await SelectionReader.read(allowCopy: allowCopy)
            guard preflight() else { return }
            ClaudeClient.warmUp()
            interrupt()
            state.reset(to: .typing)
            state.followUp = hasConversation
            state.selection = sel
            startCapturing(video: false)
            overlay.present(following: false, interactive: true, key: false)
            quick(a)
        }
    }

    /// Ouvre la barre pour écrire, même si du texte est surligné (il est joint à la question).
    func openTypingBar() {
        guard !tapInFlight, !state.agentRunning else { return }
        tapInFlight = true
        let allowCopy = !overlay.panel.isKeyWindow
        let files = overlay.panel.isKeyWindow ? [] : finderFiles()
        Task {
            defer { tapInFlight = false }
            let sel = files.isEmpty ? await SelectionReader.read(allowCopy: allowCopy) : nil
            guard preflight() else { return }
            ClaudeClient.warmUp()
            interrupt()
            state.reset(to: .typing)
            state.followUp = hasConversation
            state.selection = sel
            state.addAttachments(files)
            startCapturing(video: false)
            overlay.present(following: false, interactive: true, key: true)
            state.focusField += 1
        }
    }

    /// Action rapide (Traduire, Résumer…) : jamais exécutée par l'agent.
    func quick(_ a: QuickAction) {
        submitTyped(a.prompt(hasSelection: state.selection != nil), display: a.title, forceQuestion: true)
    }

    /// Entrée : valide l'action de l'agent en attente. Renvoie true si elle a été consommée.
    func returnKey() -> Bool {
        guard state.pendingApproval != nil else { return false }
        approve(.allow)
        return true
    }

    /// Le bouton ⌖ de la barre n'arme l'agent que pour cette bulle (rien n'est enregistré).
    func toggleAgent() {
        state.agentArmed.toggle()
        state.focusField += 1
    }

    /// Option Humanize : enregistrée, s'applique dès la prochaine question.
    func toggleHumanize() {
        Prefs.humanize.toggle()
        state.humanize = Prefs.humanize
        state.focusField += 1
    }

    func approve(_ d: AgentRunner.Decision) {
        if d == .always {
            Prefs.agentConfirm = false
            state.agentAuto = true
        }
        approvalContinuation?.resume(returning: d)
        approvalContinuation = nil
    }

    /// Renvoie true si l'Échap a servi à fermer l'interface.
    func escape() -> Bool {
        guard state.phase != .idle else { return false }
        dismiss()
        return true
    }

    func outsideClick(_ p: NSPoint) {
        guard state.phase.isOpen, !state.isStreaming, !state.agentRunning, state.phase != .thinking,
              overlay.isMeasured else { return }
        if !overlay.contains(p) { dismiss() }
    }

    func dismiss() {
        interrupt()
        speech.cancel()
        stopCapturing()
        captureTasks.forEach { $0.cancel() }
        captureTasks.removeAll()
        state.phase = .idle
        overlay.hide()
    }

    /// « /bg tâche » : l'agent travaille en arrière-plan, sans écran ni souris ; la bulle se ferme tout de suite.
    private func startBackground(_ task: String) {
        guard !task.isEmpty else {
            state.typed = "/bg "
            show(error: "Écris la tâche après /bg, par exemple : /bg convertis les PNG du Bureau en JPEG.")
            return
        }
        guard let apiKey = Prefs.apiKey else {
            show(error: "Les tâches en arrière-plan fonctionnent avec Claude : ajoute une clé Anthropic dans Réglages › Intelligence.")
            return
        }
        stopCapturing()
        captureTasks.forEach { $0.cancel() }
        captureTasks.removeAll()
        let attached = state.takeAttachments()
        // Juste après des questions : la tâche en reçoit le fil.
        var preface: [[String: Any]] = []
        let earlier = HistoryStore.shared.entries.filter { $0.conversation == conversationID }
        if hasConversation, !earlier.isEmpty {
            preface = [["type": "text", "text": "The conversation so far with the user (for context; the task below is what to do now):\n<conversation>\n"
                        + PastConversations.transcript(earlier.reversed()) + "\n</conversation>"]]
        } else {
            conversationID = UUID()
        }
        let conversation = conversationID
        let modelName = Prefs.agentModel.shortName
        dismiss()
        let n = BackgroundAgent.shared.count + 1
        Toast.show("En arrière-plan\(n > 1 ? " (\(n) tâches)" : "") : \(task.count > 60 ? String(task.prefix(60)) + "…" : task)",
                   symbol: "moon.zzz", duration: 2.5)
        Task {
            let parts = Attachments.claudeBlocks(await readAttachments(attached))
            BackgroundAgent.shared.start(task: task, preface: preface + parts, apiKey: apiKey) { summary, ok, actions in
                if !Prefs.privateMode {
                    HistoryStore.shared.add(HistoryEntry(kind: .agent, question: "/bg " + task, answer: summary,
                                                         model: modelName + " · arrière-plan", captures: actions,
                                                         conversation: conversation), screenshot: nil)
                }
                let short = summary.count > 160 ? String(summary.prefix(160)) + "…" : summary
                Toast.show((ok ? "Tâche terminée · " : "") + short,
                           symbol: ok ? "checkmark.circle.fill" : "exclamationmark.triangle.fill", duration: 7)
            }
        }
    }

    /// Reprend une conversation de l'historique : ses derniers échanges redeviennent le contexte,
    /// et la barre s'ouvre pour la suite.
    func resumeConversation(_ entry: HistoryEntry) {
        guard !state.agentRunning, PastConversations.isRecent(entry) else { return }
        let id = entry.conversation ?? UUID()
        if entry.conversation == nil { HistoryStore.shared.link(entry.id, to: id) }
        // Texte seulement (pas les captures d'alors), et de quoi poser encore quelques questions.
        let items = PastConversations.exchanges(of: entry).filter(PastConversations.isRecent).suffix(Self.maxTurns - 2)
        history.removeAll()
        compatHistory.removeAll()
        for e in items {
            let q = (e.kind == .agent ? "(Agent task) " : "") + e.question
            let a = e.answer.isEmpty ? "(no answer)" : e.answer
            history.append(["role": "user", "content": [["type": "text", "text": q]]])
            history.append(["role": "assistant", "content": [["type": "text", "text": a]]])
            compatHistory.append(["role": "user", "content": q])
            compatHistory.append(["role": "assistant", "content": a])
        }
        container = nil
        conversationID = id
        lastExchange = Date()
        agentRunner = nil
        log.notice("Conversation reprise (\(items.count, privacy: .public) échanges)")
        openTypingBar()
    }

    func newConversation() {
        history.removeAll()
        compatHistory.removeAll()
        container = nil
        conversationID = UUID()
        lastExchange = .distantPast
        state.followUp = false
        dismiss()
    }

    // MARK: - Capture

    private func preflight() -> Bool {
        guard Provider.hasCredentials else {
            log.error("Pas de clé API (\(Provider.current.shortName, privacy: .public))")
            openSettings()
            return false
        }
        if !ScreenCapturer.hasPermission {
            log.error("Enregistrement de l'écran non autorisé")
            ScreenCapturer.requestPermission()
            state.reset(to: .error)
            state.fail("Autorise « Enregistrement de l'écran » pour Intelligent Cursor dans Réglages Système › Confidentialité, puis relance l'app.")
            overlay.present(following: false, interactive: true)
            return false
        }
        return true
    }

    private func startCapturing(video: Bool) {
        target = ScreenTarget.underMouse()
        captureTasks.removeAll()
        captureFrame()
        guard video else { return }
        // Mode « vidéo » : une image toutes les 1,5 s tant que ⌘ est maintenu (4 max).
        frameTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
            onMainThread {
                guard let self, self.captureTasks.count < 4 else { return }
                self.captureFrame()
            }
        }
    }

    private func stopCapturing() {
        frameTimer?.invalidate()
        frameTimer = nil
    }

    private func captureFrame() {
        guard let target else { return }
        let mouse = NSEvent.mouseLocation
        let task = Task<CapturedFrame?, Never> {
            try? await ScreenCapturer.capture(target, mouse: mouse)
        }
        captureTasks.append(task)
        state.frameCount = captureTasks.count
    }

    // MARK: - Question → Claude

    private func ask(_ question: String, display: String? = nil, forceQuestion: Bool = false) {
        if !forceQuestion, let task = BackgroundAgent.command(question) { startBackground(task); return }
        if state.agentArmed && !forceQuestion { runAgent(question, resume: state.agentCanResume && agentRunner != nil); return }
        let provider = Provider.current
        let providerKey = provider.key
        guard provider.isReady else { openSettings(); return }
        let apiKey = providerKey ?? ""
        stopCapturing()
        state.question = display ?? question
        state.finalAnswer = nil
        state.activity = nil
        state.answer = ""
        state.note = nil
        state.phase = .thinking
        state.isStreaming = true
        let model = Prefs.model
        state.modelName = provider == .anthropic ? model.shortName : provider.modelLabel
        overlay.open(key: false)
        // Question envoyée : la bulle rend le clavier à l'app (la page retrouve le focus)
        // et redevient traversante pour la souris. ⌥-clic sur la barre pour une question de suivi.
        overlay.releaseKey()
        pointer.hide()
        speaker.reset()
        rawAnswer = ""
        pendingSeparator = false
        pointsHandled = 0

        let tasks = captureTasks
        captureTasks.removeAll()
        let attached = state.takeAttachments()
        streamTask = Task {
            var frames: [CapturedFrame] = []
            for t in tasks { if let f = await t.value { frames.append(f) } }
            guard !Task.isCancelled else { return }
            guard let last = frames.last else {
                show(error: "Impossible de capturer l'écran. Vérifie l'autorisation « Enregistrement de l'écran ».")
                return
            }
            lastFrame = last
            state.frameCount = frames.count
            let parts = await readAttachments(attached)
            guard !Task.isCancelled else { return }

            if provider != .anthropic {
                await askCompatible(provider: provider, key: providerKey, question: question, frames: frames, parts: parts)
                return
            }
            if !hasConversation { history.removeAll(); container = nil; conversationID = UUID() }
            let userMessage: [String: Any] = ["role": "user", "content": Attachments.claudeBlocks(parts) + content(for: question, frames: frames)]
            // Messages de cet échange : question, puis réponses et résultats d'outils éventuels.
            var turn: [[String: Any]] = [userMessage]
            let web = Prefs.webSearch
            let system = Self.systemPrompt(custom: Prefs.customInstructions, web: web, humanize: state.humanize)

            do {
                var result: ClaudeClient.Result
                var rounds = 0
                while true {
                    rounds += 1
                    pendingSeparator = true
                    result = try await client.stream(
                        apiKey: apiKey, model: model, effort: Prefs.effort, system: system,
                        messages: history + turn, tools: Self.questionTools(web: web), container: container,
                        onBlockStart: { [weak self] b in self?.blockStarted(b) }
                    ) { [weak self] delta in
                        self?.receive(delta)
                    }
                    guard !Task.isCancelled else { return }
                    container = result.container ?? container
                    let blocks = Self.cleaned(result.content)
                    let uses = blocks.filter { $0["type"] as? String == "tool_use" }
                    // Recherche serveur interrompue : on renvoie la réponse telle quelle, le serveur reprend.
                    if result.stopReason == "pause_turn", rounds < 8 {
                        turn.append(["role": "assistant", "content": blocks])
                        continue
                    }
                    // Appel d'une API publique : exécuté ici, puis on relance.
                    if result.stopReason == "tool_use", !uses.isEmpty, rounds < 8 {
                        turn.append(["role": "assistant", "content": blocks])
                        turn.append(["role": "user", "content": await runTools(result.content)])
                        continue
                    }
                    if !blocks.isEmpty { turn.append(["role": "assistant", "content": blocks]) }
                    break
                }
                state.activity = nil
                finish(result, turn: turn)
            } catch is CancellationError {
            } catch let e as URLError where e.code == .cancelled {
            } catch {
                guard !Task.isCancelled else { return }
                show(error: error.localizedDescription)
            }
        }
    }

    /// Blocs de réponse à renvoyer dans l'historique : champs internes et blocs texte vides retirés.
    private static func cleaned(_ content: [[String: Any]]) -> [[String: Any]] {
        content.map { $0.filter { !$0.key.hasPrefix("_") } }.filter { b in
            !(b["type"] as? String == "text" && (b["text"] as? String ?? "").isEmpty)
        }
    }

    /// Outils des questions : web (si activé) et conversations passées (si autorisées).
    private static func questionTools(web: Bool) -> [[String: Any]]? {
        let tools = (web ? WebTools.definitions : []) + (PastConversations.enabled ? [PastConversations.definition] : [])
        return tools.isEmpty ? nil : tools
    }

    private func runTools(_ content: [[String: Any]]) async -> [[String: Any]] {
        var results: [[String: Any]] = []
        for use in content where use["type"] as? String == "tool_use" {
            let id = use["id"] as? String ?? ""
            let (text, isError): (String, Bool)
            if use["_invalid"] as? Bool == true {
                (text, isError) = ("Error: the tool input was not valid JSON.", true)
            } else if use["name"] as? String == PastConversations.toolName {
                (text, isError) = (PastConversations.run(use["input"] as? [String: Any] ?? [:], excluding: conversationID), false)
            } else if use["name"] as? String == "free_api" {
                (text, isError) = await WebTools.runFreeAPI(use["input"] as? [String: Any] ?? [:])
            } else {
                (text, isError) = ("Error: unknown tool.", true)
            }
            log.notice("Outil \(use["name"] as? String ?? "?", privacy: .public) → \(isError ? "erreur" : "ok", privacy: .public)")
            results.append(["type": "tool_result", "tool_use_id": id, "content": text, "is_error": isError])
        }
        return results
    }

    private func blockStarted(_ block: [String: Any]) {
        let past = block["type"] as? String == "tool_use" && block["name"] as? String == PastConversations.toolName
        if let a = past ? PastConversations.activity : WebTools.activity(for: block) {
            state.activity = a
            if state.phase == .answering && state.answer.isEmpty && state.finalAnswer == nil { state.phase = .thinking }
        } else if block["type"] as? String == "text" {
            state.activity = nil
        }
    }

    private func content(for question: String, frames: [CapturedFrame]) -> [[String: Any]] {
        var blocks: [[String: Any]] = []
        let start = frames.first?.capturedAt ?? Date()
        for (i, f) in frames.enumerated() {
            if frames.count > 1 {
                let dt = f.capturedAt.timeIntervalSince(start)
                blocks.append(["type": "text", "text": String(format: "Screenshot %d/%d (t=+%.1fs)", i + 1, frames.count, dt)])
            }
            blocks.append(["type": "image", "source": [
                "type": "base64", "media_type": "image/jpeg", "data": f.jpeg.base64EncodedString(),
            ]])
        }
        blocks.append(["type": "text", "text": context(for: question, frames: frames)])
        return blocks
    }

    /// Texte joint aux captures : taille, position de la souris, sélection, puis la question.
    private func context(for question: String, frames: [CapturedFrame]) -> String {
        let last = frames.last!
        var context = "Last screenshot size: \(Int(last.pixelSize.width))x\(Int(last.pixelSize.height)) px."
        if let c = last.cursorInImage {
            context += " The user's mouse cursor is at (\(Int(c.x)), \(Int(c.y))) in it — \"this\", \"here\" or \"ça\" usually refers to what is under or near the cursor."
        }
        if !Prefs.pointing { context += " Pointing is disabled: do not output point tags." }
        if let sel = state.selection {
            context += "\n\nText currently selected by the user in the frontmost app (\"this\", \"ça\" refers to it):\n<selected_text>\n\(sel)\n</selected_text>"
        }
        return "\(context)\n\nQuestion: \(question)"
    }

    // MARK: - Question → autre fournisseur (API compatible OpenAI)

    private func askCompatible(provider: Provider, key: String?, question: String, frames: [CapturedFrame],
                               parts: [AttachmentPart]) async {
        let model = provider.model
        guard !model.isEmpty else {
            show(error: "Choisis un modèle \(provider.shortName) dans Réglages › Intelligence.")
            return
        }
        if !hasConversation { compatHistory.removeAll(); conversationID = UUID() }
        // Pas de recherche web ici : elle passe par les outils serveur d'Anthropic.
        let system = Self.systemPrompt(custom: Prefs.customInstructions, web: false, humanize: state.humanize)
        let attached = Attachments.compatParts(parts)
        var text = (attached.text.isEmpty ? "" : attached.text + "\n\n") + context(for: question, frames: frames)
        // Pas d'outils ici : si la question parle d'une conversation passée, on la joint directement.
        let stored = text
        if PastConversations.enabled && PastConversations.mentionsPast(question) {
            text = "<past_conversations>\n\(PastConversations.digest(query: "", excluding: conversationID, maxChars: 12_000))\n</past_conversations>\n\n" + text
        }
        let pictures = attached.images + frames.map { (mime: "image/jpeg", data: $0.jpeg) }
        var images: [[String: Any]] = pictures.map { p in
            let url = "data:\(p.mime);base64,\(p.data.base64EncodedString())"
            // Mistral attend l'URL directement, les autres un objet { url }.
            let image: Any = provider == .mistral ? url : ["url": url]
            return ["type": "image_url", "image_url": image]
        }
        images.append(["type": "text", "text": text])
        var user: [String: Any] = ["role": "user", "content": images]
        var withoutImages = false
        let onText: @MainActor (String) -> Void = { [weak self] delta in self?.receive(delta) }
        do {
            var result: CompatClient.Result
            do {
                result = try await CompatClient.stream(provider: provider, key: key, model: model, system: system,
                                                       messages: compatHistory + [user], onText: onText)
            } catch let e as ProviderError where e.imagesRejected && rawAnswer.isEmpty && !Task.isCancelled {
                // Modèle sans vision : on repose la question sans la capture d'écran.
                log.notice("\(provider.shortName, privacy: .public) : images refusées, nouvel essai sans capture")
                withoutImages = true
                user["content"] = text + "\n\n(No screenshot: this model cannot read images. Answer from the question alone and do not output point tags.)"
                result = try await CompatClient.stream(provider: provider, key: key, model: model, system: system,
                                                       messages: compatHistory + [user], onText: onText)
            }
            guard !Task.isCancelled else { return }
            state.activity = nil
            state.isStreaming = false
            if state.phase == .thinking { state.phase = .answering }
            guard !result.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                show(error: "\(provider.shortName) n'a rien répondu (\(result.finishReason ?? "réponse vide")). Essaie un autre modèle.")
                return
            }
            if speaks { speaker.update(with: Self.spoken(state.answer, state.finalAnswer), language: Prefs.language, final: true) }
            scheduleAutoHide()
            if withoutImages {
                state.note = "Ce modèle ne lit pas les images : réponse sans capture d'écran. Choisis un modèle « vision » pour qu'il voie ton écran."
            } else if result.finishReason == "length" {
                state.note = "Réponse coupée (limite de longueur du modèle)."
            }
            record(.question, captures: state.frameCount, screenshot: lastFrame?.jpeg)
            guard !state.privateMode else { return }
            // Historique sans images : les tours suivants envoient leur propre capture.
            compatHistory.append(["role": "user", "content": stored])
            compatHistory.append(["role": "assistant", "content": result.text])
            lastExchange = Date()
        } catch is CancellationError {
        } catch let e as URLError where e.code == .cancelled {
        } catch {
            guard !Task.isCancelled else { return }
            show(error: error.localizedDescription)
        }
    }

    private func receive(_ delta: String) {
        guard state.phase == .thinking || state.phase == .answering else { return }
        if pendingSeparator {
            pendingSeparator = false
            if !rawAnswer.isEmpty && !rawAnswer.hasSuffix("\n") { rawAnswer += "\n\n" }
        }
        rawAnswer += delta
        if state.phase == .thinking { state.phase = .answering }
        state.activity = nil
        let (tagged, points) = Self.parse(rawAnswer)
        let (display, final) = Self.splitAnswer(tagged)
        state.answer = display
        if state.finalAnswer != final { state.finalAnswer = final }
        if state.pointCount != points.count { state.pointCount = points.count }

        if Prefs.pointing, let frame = lastFrame, points.count > pointsHandled {
            for p in points[pointsHandled...] {
                pointer.enqueue(frame.screenPoint(forImagePoint: p.point), label: state.discreet ? "" : p.label)
            }
            pointsHandled = points.count
        }
        if speaks { speaker.update(with: Self.spoken(display, final), language: Prefs.language, final: false) }
    }

    private func finish(_ result: ClaudeClient.Result, turn: [[String: Any]]) {
        state.isStreaming = false
        if state.phase == .thinking { state.phase = .answering }
        if speaks { speaker.update(with: Self.spoken(state.answer, state.finalAnswer), language: Prefs.language, final: true) }
        scheduleAutoHide()

        if result.stopReason == "refusal" {
            state.note = "Claude a refusé de répondre à cette demande."
            if state.answer.isEmpty && state.finalAnswer == nil { state.answer = "Je ne peux pas aider avec ça." }
            return
        }
        if let used = result.model, !used.hasPrefix(Prefs.model.rawValue) {
            state.note = "Réponse fournie par \(used) (modèle de repli)."
        }
        // On garde les réponses telles quelles (blocs de réflexion et résultats d'outils compris).
        guard turn.count > 1, turn.last?["role"] as? String == "assistant" else { return }
        record(.question, captures: state.frameCount, screenshot: lastFrame?.jpeg)
        guard !state.privateMode else { return }
        history.append(contentsOf: turn)
        lastExchange = Date()
    }

    private func show(error: String) {
        stopCapturing()
        state.fail(error)
        if overlay.isVisible { overlay.open(key: false) } else { overlay.present(following: false, interactive: true) }
    }

    private var speaks: Bool { Prefs.speakAnswers && !state.discreet }

    /// Historique local, sauf en mode privé.
    private func record(_ kind: HistoryEntry.Kind, captures: Int, screenshot: Data?) {
        guard !state.privateMode, !state.question.isEmpty else { return }
        let answer = [state.finalAnswer, state.answer].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: "\n\n")
        HistoryStore.shared.add(HistoryEntry(kind: kind, question: state.question, answer: answer,
                                             model: state.modelName, captures: captures, conversation: conversationID),
                                screenshot: screenshot)
    }

    /// Mode discret : la réponse s'efface seule après quelques secondes (sauf si la souris est dessus).
    private func scheduleAutoHide() {
        guard state.discreet else { return }
        autoHideGeneration += 1
        let gen = autoHideGeneration
        onMain(after: 10) { [weak self] in
            do {
                guard let self, gen == self.autoHideGeneration, self.state.phase == .answering,
                      !self.state.isStreaming, !self.state.agentRunning else { return }
                if self.overlay.contains(NSEvent.mouseLocation) || !self.state.typed.isEmpty {
                    self.scheduleAutoHide()
                } else {
                    self.dismiss()
                }
            }
        }
    }

    // MARK: - Mode Agent

    // MARK: - Pièces jointes

    /// Fichiers / dossiers sélectionnés dans le Finder au premier plan (si l'option est active).
    private func finderFiles() -> [URL] { Prefs.attachFinderSelection ? FinderSelection.read() : [] }

    private func attach(_ urls: [URL]) {
        state.addAttachments(urls)
        if state.canType { overlay.open(key: true); state.focusField += 1 }
    }

    /// Trombone : choisir des fichiers ou des dossiers.
    private func pickAttachments() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = true
        panel.prompt = "Joindre"
        panel.message = "Fichiers ou dossiers à joindre à ta question"
        panel.level = .popUpMenu
        NSApp.activate(ignoringOtherApps: true)
        panel.begin { [weak self] response in
            onMainThread {
                guard let self else { return }
                if response == .OK { self.state.addAttachments(panel.urls) }
                if self.state.canType { self.overlay.open(key: true); self.state.focusField += 1 }
            }
        }
    }

    private func readAttachments(_ attached: [Attachment]) async -> [AttachmentPart] {
        guard !attached.isEmpty else { return [] }
        state.activity = attached.count > 1 ? "Je lis les \(attached.count) pièces jointes…" : "Je lis \(attached[0].name)…"
        let parts = await Task.detached(priority: .userInitiated) { Attachments.read(attached) }.value
        state.activity = nil
        return parts
    }

    // MARK: - Pause, arrêt et relance de l'agent

    /// Raccourci Pause : en cours → pause ; en pause → reprise ; tâche finie ou arrêtée → relance.
    func pauseOrResumeAgent() {
        if state.agentPaused { resumeAgent(note: state.typed); return }
        if state.agentRunning {
            guard !pauseRequested else { return }
            pauseRequested = true
            state.narration = "Pause demandée : je m'arrête après l'action en cours…"
            log.notice("Agent : pause demandée")
            return
        }
        if state.agentCanResume, agentRunner != nil, state.phase != .idle {
            let note = state.typed.trimmingCharacters(in: .whitespacesAndNewlines)
            state.typed = ""
            runAgent(note, resume: true)
        }
    }

    private func resumeAgent(note: String) {
        guard state.agentPaused else { return }
        log.notice("Agent : reprise")
        pauseRequested = false
        state.agentPaused = false
        state.typed = ""
        let n = note.trimmingCharacters(in: .whitespacesAndNewlines)
        state.narration = n.isEmpty ? "Reprise…" : "Reprise : « \(n) »"
        overlay.releaseKey()      // le clavier revient à l'app où l'agent travaille
        resumeContinuation?.resume(returning: note)
        resumeContinuation = nil
    }

    /// Appelé par l'agent avant chaque action.
    private func waitIfPaused() async throws -> String? {
        guard pauseRequested else { return nil }
        state.agentPaused = true
        state.narration = ""
        overlay.passThrough = false
        log.notice("Agent : en pause")
        let note = await withCheckedContinuation { resumeContinuation = $0 }
        pauseRequested = false
        state.agentPaused = false
        try Task.checkCancellation()
        guard let note else { throw CancellationError() }
        return note
    }

    /// Arrête l'agent mais garde sa conversation : le raccourci Pause (ou une nouvelle consigne) le relance.
    func stopAgent() {
        guard state.agentRunning else { return }
        log.notice("Agent : arrêté par l'utilisateur")
        streamTask?.cancel()
        streamTask = nil
        approvalContinuation?.resume(returning: .stop)
        approvalContinuation = nil
        resumeContinuation?.resume(returning: nil)
        resumeContinuation = nil
        pauseRequested = false
        overlay.passThrough = false
        pointer.hide()
        state.pendingApproval = nil
        state.agentPaused = false
        state.agentRunning = false
        state.isStreaming = false
        state.narration = ""
        state.phase = .answering
        let key = Command.pauseAgent.shortcutLabel
        state.answer = "Agent arrêté." + (key.map { " Appuie sur \($0) pour le relancer" } ?? " Écris une consigne pour le relancer")
            + " (tu peux d'abord écrire une précision ici)."
        state.agentCanResume = agentRunner != nil
    }

    private func runAgent(_ task: String, resume: Bool = false) {
        let resume = resume && agentRunner != nil
        guard let apiKey = Prefs.apiKey else {
            if Provider.current == .anthropic { openSettings() } else {
                show(error: "Le mode Agent fonctionne avec Claude : ajoute aussi une clé Anthropic dans Réglages › Intelligence (tes questions resteront sur \(Provider.current.shortName)).")
            }
            return
        }
        log.notice("\(resume ? "Agent : relance" : "Agent : nouvelle tâche (\(Prefs.agentConfirm ? "avec validation" : "AUTOMATIQUE"))", privacy: .public)")
        stopCapturing()
        state.question = resume ? (task.isEmpty ? "Continuer la tâche" : task) : task
        state.answer = ""
        state.note = nil
        state.phase = .thinking
        state.isStreaming = true
        state.isAgentTask = true
        state.agentRunning = true
        state.agentCanResume = false
        state.agentPaused = false
        pauseRequested = false
        if !resume { state.agentSteps = [] }
        state.narration = ""
        let model = Prefs.agentModel
        state.modelName = model.shortName
        overlay.open(key: false)
        overlay.releaseKey()      // le clavier doit revenir à l'app où l'agent va travailler
        pointer.hide()
        speaker.reset()

        let tasks = captureTasks
        captureTasks.removeAll()
        let attached = state.takeAttachments()
        let target = self.target ?? ScreenTarget.underMouse()
        // Nouvelle tâche juste après des questions (ou une conversation reprise) : l'agent en reçoit le fil.
        var preface: [[String: Any]] = []
        if !resume {
            let earlier = HistoryStore.shared.entries.filter { $0.conversation == conversationID }
            if hasConversation, !earlier.isEmpty {
                preface = [["type": "text", "text": "The conversation so far with the user (for context; the task below is what to do now):\n<conversation>\n"
                            + PastConversations.transcript(earlier.reversed()) + "\n</conversation>"]]
            } else {
                conversationID = UUID()
            }
        }
        streamTask = Task {
            var frames: [CapturedFrame] = []
            for t in tasks { if let f = await t.value { frames.append(f) } }
            guard !Task.isCancelled else { return }
            let first = frames.last
            let runner: AgentRunner
            if resume, let existing = agentRunner {
                runner = existing
            } else {
                guard let first, let target else {
                    state.agentRunning = false
                    show(error: "Impossible de capturer l'écran. Vérifie l'autorisation « Enregistrement de l'écran ».")
                    return
                }
                runner = AgentRunner(target: target, firstFrame: first, confirmEachAction: Prefs.agentConfirm)
            }
            let parts = preface + Attachments.claudeBlocks(await readAttachments(attached))
            guard !Task.isCancelled else { return }
            state.agentAuto = !Prefs.agentConfirm
            agentRunner = runner
            runner.waitIfPaused = { [weak self] in try await self?.waitIfPaused() }
            runner.onStep = { [weak self] step in
                guard let self else { return }
                if self.state.phase == .thinking { self.state.phase = .answering }
                self.state.agentSteps.append(step)
            }
            runner.onNarration = { [weak self] text in
                guard let self else { return }
                if self.state.phase == .thinking { self.state.phase = .answering }
                let last = text.split(separator: "\n").last.map(String.init) ?? text
                self.state.narration = last.trimmingCharacters(in: .whitespaces)
            }
            runner.approve = { [weak self] desc, point in
                await self?.requestApproval(desc, at: point) ?? .stop
            }
            runner.setPassThrough = { [weak self] on in self?.overlay.passThrough = on }

            do {
                // L'agent a besoin d'un minimum de réflexion pour agir correctement.
                let effort = Prefs.effort == "low" ? "medium" : Prefs.effort
                let out = resume
                    ? try await runner.resume(instruction: task, attachments: parts)
                    : try await runner.run(task: task, attachments: parts, apiKey: apiKey, model: model, effort: effort,
                                           custom: Prefs.customInstructions, fast: Prefs.agentFast)
                guard !Task.isCancelled else { return }
                log.notice("Agent : terminé (\(out.actions, privacy: .public) actions\(out.refused ? ", refus" : "", privacy: .public))")
                state.agentRunning = false
                state.isStreaming = false
                state.phase = .answering
                state.narration = ""
                state.answer = out.summary.isEmpty ? "C'est fait." : out.summary
                if out.refused { state.note = "Claude a refusé d'effectuer cette tâche." }
                state.agentCanResume = !out.refused
                record(.agent, captures: out.actions, screenshot: first?.jpeg)
                scheduleAutoHide()
            } catch is CancellationError {
                // Arrêt depuis la demande de validation : on garde la conversation pour une relance.
                if !Task.isCancelled && state.agentRunning { stopAgent() }
            } catch let e as URLError where e.code == .cancelled {
            } catch {
                guard !Task.isCancelled else { return }
                state.agentRunning = false
                state.agentPaused = false
                show(error: error.localizedDescription)
                state.agentCanResume = true
            }
        }
    }

    private func requestApproval(_ description: String, at point: CGPoint?) async -> AgentRunner.Decision {
        if state.phase == .thinking { state.phase = .answering }
        state.pendingApproval = description
        if let point { pointer.hide(); pointer.enqueue(point, label: "") }
        let decision = await withCheckedContinuation { approvalContinuation = $0 }
        state.pendingApproval = nil
        pointer.hide()
        return decision
    }

    private func interrupt() {
        approve(.stop)
        pauseRequested = false
        resumeContinuation?.resume(returning: nil)
        resumeContinuation = nil
        state.agentRunning = false
        state.agentPaused = false
        overlay.passThrough = false
        streamTask?.cancel()
        streamTask = nil
        speaker.reset()
        pointer.hide()
    }

    /// Texte à copier ou insérer : la réponse pure si Claude l'a balisée, sinon toute la réponse sans Markdown.
    private var reusableText: String {
        if let f = state.finalAnswer, !f.isEmpty { return f }
        return Self.plain(state.answer)
    }

    func copyAnswer() {
        let text = reusableText
        guard !text.isEmpty else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        state.copyFlash += 1
    }

    /// Tape la réponse dans le champ actif de l'app au premier plan (remplace la sélection s'il y en a une).
    func insertAnswer() {
        let text = reusableText
        guard !text.isEmpty else { return }
        overlay.releaseKey()
        dismiss()
        Task {
            try? await Task.sleep(for: .milliseconds(150))
            await Paster.paste(text)
        }
    }

    // MARK: - Réponse « pure »

    private static let answerOpen = "<answer>", answerClose = "</answer>"

    /// Sépare le contenu de <answer>…</answer> (affiché dans un champ copiable) du reste du texte.
    /// Une balise encore incomplète en fin de flux est masquée.
    static func splitAnswer(_ text: String) -> (String, String?) {
        var body = text
        // Masque « <", « <ans »… en cours d'écriture.
        if let lt = body.range(of: "<", options: .backwards) {
            let pending = body[lt.lowerBound...].lowercased()
            if !pending.contains(">") && (answerOpen.hasPrefix(pending) || answerClose.hasPrefix(pending)) {
                body = String(body[..<lt.lowerBound])
            }
        }
        guard let open = body.range(of: answerOpen, options: .caseInsensitive) else { return (body, nil) }
        let after = body[open.upperBound...]
        let final: Substring, rest: String
        if let close = after.range(of: answerClose, options: .caseInsensitive) {
            final = after[..<close.lowerBound]
            rest = String(body[..<open.lowerBound]) + String(after[close.upperBound...])
        } else {
            final = after
            rest = String(body[..<open.lowerBound])
        }
        let f = final.trimmingCharacters(in: .whitespacesAndNewlines)
        return (rest.trimmingCharacters(in: .whitespacesAndNewlines), f.isEmpty ? nil : f)
    }

    /// Markdown léger retiré (**, `, puces).
    static func plain(_ md: String) -> String {
        md.replacingOccurrences(of: "**", with: "")
            .replacingOccurrences(of: "`", with: "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func spoken(_ body: String, _ final: String?) -> String {
        [final, body].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: ". ")
    }

    // MARK: - Balises de pointage

    struct PointTag { let point: CGPoint; let label: String }

    private static let tagRegex = try! NSRegularExpression(
        pattern: #"\[\[\s*point\s*:\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)\s*(?:\|([^\]]*))?\]\]"#,
        options: [.caseInsensitive])

    /// Retire les balises [[point:x,y|libellé]] du texte et les renvoie à part.
    /// Une balise encore incomplète en fin de flux est masquée.
    static func parse(_ raw: String) -> (String, [PointTag]) {
        let ns = raw as NSString
        var points: [PointTag] = []
        var out = ""
        var cursor = 0
        for m in tagRegex.matches(in: raw, range: NSRange(location: 0, length: ns.length)) {
            out += ns.substring(with: NSRange(location: cursor, length: m.range.location - cursor))
            cursor = m.range.location + m.range.length
            let x = Double(ns.substring(with: m.range(at: 1))) ?? 0
            let y = Double(ns.substring(with: m.range(at: 2))) ?? 0
            let label = m.range(at: 3).location != NSNotFound
                ? ns.substring(with: m.range(at: 3)).trimmingCharacters(in: .whitespaces) : ""
            points.append(PointTag(point: CGPoint(x: x, y: y), label: label))
        }
        var tail = ns.substring(from: cursor)
        // Masque une balise en cours d'écriture : « [ », « [[poi », « [[point:12,3 »…
        if let r = tail.range(of: "[", options: .backwards) {
            var start = r.lowerBound
            if start > tail.startIndex, tail[tail.index(before: start)] == "[" { start = tail.index(before: start) }
            let pending = tail[start...].lowercased()
            if !pending.contains("]") && (pending.hasPrefix("[[") || "[[point:".hasPrefix(pending)) {
                tail = String(tail[..<start])
            }
        }
        out += tail
        out = out.replacingOccurrences(of: #"[ \t]+([,.;:!?])"#, with: "$1", options: .regularExpression)
            .replacingOccurrences(of: #"[ \t]{2,}"#, with: " ", options: .regularExpression)
        return (out.trimmingCharacters(in: .whitespacesAndNewlines), points)
    }

    // MARK: - Prompt système

    /// Prompt de base + instructions personnelles de l'utilisateur (prioritaires sur le style par défaut).
    static func systemPrompt(custom: String, web: Bool, humanize: Bool) -> String {
        let base = basePrompt + (web ? webPrompt : "") + (humanize ? humanizePrompt : "")
        let c = custom.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !c.isEmpty else { return base }
        return base + """


        The user has set the following standing instructions. Follow them for every answer; they \
        take precedence over the style guidance above (for example, if they ask for no text, reply \
        with only the point tags; if they ask for only the answer, reply with only the <answer> tag):
        <user_instructions>
        \(c)
        </user_instructions>
        """
    }

    static let basePrompt = """
    You are Intelligent Cursor, an assistant that lives next to the user's mouse cursor on macOS. \
    With each question you receive one or more screenshots of the user's current screen. When there \
    are several, they form a short sequence over time and the last one is the most recent. The \
    question may come from speech recognition, so it can contain transcription mistakes: infer the \
    intended meaning.

    Answer using what you can see on the screen. Your answer appears in a small bubble near the \
    cursor and may be read aloud, so:
    - Be direct and concise: usually 1 to 4 short sentences, or a short list of steps. Go longer \
    only when the user explicitly asks for detail, code, or a full explanation.
    - Reply in the language of the question.
    - Use light Markdown only: **bold**, `inline code`, short "- " lists. No headings, no tables.
    - Don't describe the screenshot back to the user unless they asked what is on the screen.

    Pointing: when showing where something is on screen helps (a button, menu item, field, error, \
    setting…), put a tag [[point:X,Y|label]] right where you mention that element, where X,Y are \
    absolute pixel coordinates of the element's center in the LAST screenshot (origin at the top \
    left) and label is 1 to 4 words. At most 3 tags per answer, in the order the user should look \
    at them. Never mention coordinates in plain text.

    Reusable answer: when the question has a short, definite result the user may want to copy or \
    paste (a value, number, date, word, name, choice, translation, corrected text, command or short \
    snippet), put exactly that result, and nothing else, inside <answer>…</answer>, once, at the very \
    start of your reply. It is shown in its own copyable field, so don't repeat it afterwards; any \
    explanation goes after the tag. Don't use the tag for open-ended explanations, summaries or advice.

    If a <selected_text> block is provided, the user is referring to that text first.

    If what is needed isn't visible on the screen, say so briefly and tell the user what to open or \
    where to look.
    """

    /// Style demandé par l'utilisateur (option Humanize).
    nonisolated static let humanizeStyle = """
    en 2 ou 3 phrases maximum. Style : naturel et humain, un peu général et pas très précis, comme \
    quelqu'un qui a compris l'idée sans connaître tous les détails. Pas de jargon inutile, pas de liste, \
    pas de structure ni de formulations typiques d'une IA, pas de phrases trop parfaites. La réponse doit \
    quand même rester correcte et valable, avec un petit côté approximatif, comme si c'était écrit \
    rapidement et sous pression.
    """

    static let humanizePrompt = """


    Humanize style is ON: it replaces the default style guidance above. Write every answer \
    \(humanizeStyle)
    Reply in the language of the question, in plain text: no Markdown, no lists, and no <answer> tag \
    unless the request explicitly asks for one (otherwise the whole reply is what the user will copy). \
    Point tags are still allowed when pointing helps.
    """

    static let webPrompt = """


    Tools: you can search the web (web_search), read a page (web_fetch) and call free public JSON \
    APIs (free_api: weather, exchange rates, Wikipedia, holidays, crypto prices…). Use them only when \
    the answer depends on current or external information that is not on the screen (news, weather, \
    prices, scores, recent facts, documentation). Prefer free_api when one of its APIs answers \
    directly. Don't announce the search; just answer, concisely, naming the source in a few words \
    when it matters. Don't add links unless asked.
    """
}
