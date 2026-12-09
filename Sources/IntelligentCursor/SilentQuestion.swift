import AppKit
import SwiftUI

/// Question silencieuse (désactivée par défaut, Réglages › Général) : un raccourci envoie la capture de
/// l'écran avec une question préenregistrée, sans ouvrir de bulle. Selon le réglage, la réponse :
///  • s'affiche au survol d'un petit point (clic sur le point : copie) ;
///  • s'écrit à vitesse humaine dans le prochain champ cliqué ;
///  • est copiée dans le presse-papiers ;
///  • ou l'agent fait lui-même ce que demande l'écran, sans validation et sans rien envoyer à la fin.
/// Seul indice visible : un point de quelques pixels près du curseur, absent des captures et partages d'écran.
@MainActor
final class SilentQuestion {
    private let state: AppState
    private let model = SilentDotModel()
    private let panel: FloatingPanel = {
        let p = FloatingPanel()
        p.ignoresMouseEvents = true
        p.level = .popUpMenu
        return p
    }()
    private let client = ClaudeClient()

    private var task: Task<Void, Never>?
    private var hoverTimer: Timer?
    private var anchor: NSPoint = .zero
    private var answer = ""
    private var delivery: SilentDelivery = .hover
    private var generation = 0
    private var armedAt = Date.distantPast
    private var agent: AgentRunner?
    private var fadingOut = false
    /// Surbrillance : un panneau très léger par élément à surligner.
    private var highlights: [FloatingPanel] = []
    private var pendingBoxes: [CGRect] = []
    /// Écrire à l'écran : zone (écran AppKit), texte et encre adaptée au fond.
    private var pendingNotes: [(rect: CGRect, text: String, darkBackground: Bool)] = []
    private static let notesLifetime: TimeInterval = 600
    private var fadeGeneration = 0

    private static let lifetime: TimeInterval = 180

    init(state: AppState) {
        self.state = state
    }

    var isActive: Bool { model.phase != .hidden }

    // MARK: - Déclenchement

    func trigger() {
        guard Prefs.silentEnabled else { return }
        cancel()
        guard Provider.hasCredentials else { Toast.show("Question silencieuse : ajoute une clé API dans Réglages", symbol: "key"); return }
        guard ScreenCapturer.hasPermission else {
            ScreenCapturer.requestPermission()
            Toast.show("Autorise « Enregistrement de l'écran » pour Intelligent Cursor", symbol: "rectangle.dashed")
            return
        }
        delivery = Prefs.silentDelivery
        if delivery == .agent && Prefs.apiKey == nil {
            Toast.show("L'agent auto fonctionne avec Claude : ajoute une clé Anthropic", symbol: "key")
            return
        }
        generation += 1
        anchor = NSEvent.mouseLocation
        answer = ""
        setPhase(.thinking)
        let question = Prefs.silentQuestion
        guard let target = ScreenTarget.underMouse() else { fail(); return }
        let mouse = anchor
        let gen = generation
        task = Task { [weak self] in
            // Laisse le point s'afficher (il n'apparaît de toute façon pas dans la capture).
            guard let frame = try? await ScreenCapturer.capture(target, mouse: mouse) else {
                self?.fail(gen); return
            }
            guard let self, !Task.isCancelled, gen == self.generation else { return }
            if self.delivery == .agent {
                await self.runAgent(question, target: target, frame: frame, gen: gen)
            } else {
                await self.ask(question, frame: frame, gen: gen)
            }
        }
    }

    /// Échap : annule ce qui est en cours (réflexion, frappe, agent) et efface le point.
    @discardableResult
    func cancel() -> Bool {
        guard isActive else { return false }
        generation += 1
        task?.cancel()
        task = nil
        agent = nil
        hide()
        return true
    }

    /// Clic n'importe où (event tap). Sur le point : copie la réponse. Ailleurs, en mode « écrire au clic » :
    /// la réponse s'écrit dans le champ cliqué.
    func mouseDown(_ p: NSPoint) {
        guard isActive else { return }
        if panel.isVisible && panel.frame.contains(p) {
            if model.phase == .ready { copyAndClose() } else if model.phase == .armed { cancel() }
            return
        }
        // Surbrillance : le clic (sur l'option surlignée, en général) l'efface.
        // Écrire à l'écran : les clics servent à remplir la page, ils n'effacent rien (Échap le fait).
        if model.phase == .highlighted && delivery == .annotate { return }
        if model.phase == .highlighted {
            let gen = generation
            onMain(after: 0.35) { [weak self] in
                guard let self, gen == self.generation else { return }
                self.generation += 1
                self.hide()
            }
            return
        }
        guard model.phase == .armed, Date().timeIntervalSince(armedAt) > 0.3 else { return }
        startTyping()
    }

    // MARK: - Question

    private func ask(_ question: String, frame: CapturedFrame, gen: Int) async {
        let provider = Provider.current
        let text = context(question, frame: frame)
        let system = Self.systemPrompt(custom: Prefs.customInstructions, humanize: Prefs.humanize, typing: delivery == .typeOnClick,
                                       boxes: delivery == .highlight, notes: delivery == .annotate)
        var raw = ""
        var modelName = ""
        do {
            if provider == .anthropic {
                guard let key = Prefs.apiKey else { fail(gen); return }
                let m = Prefs.model
                modelName = m.shortName
                let content: [[String: Any]] = [
                    ["type": "image", "source": ["type": "base64", "media_type": "image/jpeg", "data": frame.jpeg.base64EncodedString()]],
                    ["type": "text", "text": text],
                ]
                let r = try await client.stream(apiKey: key, model: m, effort: Prefs.effort, system: system,
                                                messages: [["role": "user", "content": content]]) { _ in }
                raw = r.content.filter { $0["type"] as? String == "text" }.compactMap { $0["text"] as? String }.joined()
            } else {
                let model = provider.model
                guard !model.isEmpty else { fail(gen); return }
                modelName = provider.modelLabel
                let url = "data:image/jpeg;base64,\(frame.jpeg.base64EncodedString())"
                let image: Any = provider == .mistral ? url : ["url": url]
                let content: [[String: Any]] = [["type": "image_url", "image_url": image], ["type": "text", "text": text]]
                let r = try await CompatClient.stream(provider: provider, key: provider.key, model: model, system: system,
                                                      messages: [["role": "user", "content": content]]) { _ in }
                raw = r.text
            }
        } catch {
            log.error("Question silencieuse : \(error.localizedDescription, privacy: .public)")
            fail(gen)
            return
        }
        guard !Task.isCancelled, gen == generation else { return }
        let (boxes, rest) = Self.extractBoxes(raw)
        pendingBoxes = boxes.map { Self.screenRect($0, in: frame) }
        let (notes, rest2) = Self.extractNotes(rest)
        let pixels = notes.isEmpty ? nil : NSBitmapImageRep(data: frame.jpeg)
        pendingNotes = notes.map { n in
            (Self.screenRect(n.rect, in: frame).insetBy(dx: 3, dy: 2), n.text, Self.isDark(n.rect, in: pixels))
        }
        raw = rest2
        let (tagged, _) = Assistant.parse(raw)
        let (display, final) = Assistant.splitAnswer(tagged)
        answer = (final?.isEmpty == false ? final! : Assistant.plain(display)).trimmingCharacters(in: .whitespacesAndNewlines)
        if answer.isEmpty && !pendingNotes.isEmpty { answer = pendingNotes.map(\.text).joined(separator: "\n") }
        guard !answer.isEmpty else { fail(gen); return }
        record(question: question, answer: answer, model: modelName, kind: .question, screenshot: frame.jpeg)
        deliver()
    }

    private func context(_ question: String, frame: CapturedFrame) -> String {
        var s = "Screenshot size: \(Int(frame.pixelSize.width))x\(Int(frame.pixelSize.height)) px."
        if let c = frame.cursorInImage {
            s += " The user's mouse cursor is at (\(Int(c.x)), \(Int(c.y))) in it: the question they mean is most likely under or near it."
        }
        return s + "\n\nQuestion: \(question)"
    }

    /// Rectangles `<box>x1,y1,x2,y2</box>` (pixels de la capture) retirés de la réponse.
    static func extractBoxes(_ raw: String) -> ([CGRect], String) {
        let pattern = #"<box>\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*</box>"#
        guard let re = try? NSRegularExpression(pattern: pattern) else { return ([], raw) }
        let ns = raw as NSString
        var boxes: [CGRect] = []
        for m in re.matches(in: raw, range: NSRange(location: 0, length: ns.length)) {
            let v = (1...4).compactMap { Double(ns.substring(with: m.range(at: $0))) }
            guard v.count == 4 else { continue }
            let r = CGRect(x: min(v[0], v[2]), y: min(v[1], v[3]), width: abs(v[2] - v[0]), height: abs(v[3] - v[1]))
            if r.width >= 2, r.height >= 2 { boxes.append(r) }
        }
        let rest = re.stringByReplacingMatches(in: raw, range: NSRange(location: 0, length: ns.length), withTemplate: "")
        return (Array(boxes.prefix(6)), rest)
    }

    /// Annotations `<write>x1,y1,x2,y2|texte</write>` (pixels de la capture) retirées de la réponse.
    static func extractNotes(_ raw: String) -> ([(rect: CGRect, text: String)], String) {
        let n = #"\s*(-?[\d.]+)\s*"#
        let pattern = "<write>" + n + "," + n + "," + n + "," + n + #"\|([\s\S]*?)</write>"#
        guard let re = try? NSRegularExpression(pattern: pattern) else { return ([], raw) }
        let ns = raw as NSString
        var notes: [(rect: CGRect, text: String)] = []
        for m in re.matches(in: raw, range: NSRange(location: 0, length: ns.length)) {
            let v = (1...4).compactMap { Double(ns.substring(with: m.range(at: $0))) }
            let text = ns.substring(with: m.range(at: 5)).trimmingCharacters(in: .whitespacesAndNewlines)
            guard v.count == 4, !text.isEmpty else { continue }
            let r = CGRect(x: min(v[0], v[2]), y: min(v[1], v[3]), width: abs(v[2] - v[0]), height: abs(v[3] - v[1]))
            if r.width >= 4, r.height >= 4 { notes.append((r, text)) }
        }
        let rest = re.stringByReplacingMatches(in: raw, range: NSRange(location: 0, length: ns.length), withTemplate: "")
        return (Array(notes.prefix(60)), rest)
    }

    /// Le fond de cette zone de la capture est-il sombre ? (pour choisir une encre lisible)
    private static func isDark(_ r: CGRect, in rep: NSBitmapImageRep?) -> Bool {
        guard let rep, rep.pixelsWide > 0 else { return false }
        var sum = 0.0, n = 0.0
        let steps = 6
        for i in 0..<steps {
            for j in 0..<steps {
                let x = Int(r.minX + (r.width * (Double(i) + 0.5) / Double(steps)))
                let y = Int(r.minY + (r.height * (Double(j) + 0.5) / Double(steps)))
                guard x >= 0, y >= 0, x < rep.pixelsWide, y < rep.pixelsHigh,
                      let c = rep.colorAt(x: x, y: y)?.usingColorSpace(.sRGB) else { continue }
                sum += 0.2126 * c.redComponent + 0.7152 * c.greenComponent + 0.0722 * c.blueComponent
                n += 1
            }
        }
        return n > 0 && sum / n < 0.45
    }

    /// Rectangle de la capture (pixels, origine en haut à gauche) → rectangle écran AppKit, avec une petite marge.
    private static func screenRect(_ r: CGRect, in frame: CapturedFrame) -> CGRect {
        let a = frame.screenPoint(forImagePoint: CGPoint(x: r.minX, y: r.minY))
        let b = frame.screenPoint(forImagePoint: CGPoint(x: r.maxX, y: r.maxY))
        return CGRect(x: min(a.x, b.x), y: min(a.y, b.y), width: abs(b.x - a.x), height: abs(b.y - a.y)).insetBy(dx: -3, dy: -2)
    }

    static func systemPrompt(custom: String, humanize: Bool, typing: Bool, boxes: Bool = false, notes: Bool = false) -> String {
        var s = """
        You see a screenshot of the user's screen. Answer their question about it.
        Output ONLY the answer itself, ready to use as is: no preamble, no explanation, no Markdown, no quotes, \
        no point tags. Keep it as short as the question allows (a word, a letter, a number, a sentence). \
        If the screen asks for a longer text (an essay, a message to write), write that text and nothing else. \
        Answer in the language of the question shown on screen. Never describe the screen, the cursor or \
        your reasoning, and never say which question you picked: just the answer.
        """
        if typing {
            s += "\nThe answer will be typed into a text field: one paragraph, no line breaks unless the text truly needs them."
        }
        if boxes {
            s += """

            The right answer will be lightly highlighted on the user's screen. After the answer, if it is visible on the \
            screenshot (a multiple-choice option, a checkbox, a word, a cell, a button…), add one tag per element to \
            highlight: <box>x1,y1,x2,y2</box>, the tight bounding box of that element (for an option: its whole label), \
            in screenshot pixels, origin at the top left. Several correct options: one box each. \
            If the answer is not shown on screen, add no box.
            """
        }
        if humanize {
            s += "\nWrite like a person, naturally: no em dashes, no lists, no stock phrases."
        }
        if notes {
            s += """

            The answers will be written directly on the user's screen, over what you see, as if by hand. \
            Find every place that needs an answer (each empty cell of a table, each blank, each field, each question \
            without its answer) and output one tag per place: <write>x1,y1,x2,y2|answer</write>, where x1,y1,x2,y2 is \
            the empty area where the answer must appear (the empty cell itself, the blank, or the free space right \
            next to the question), in screenshot pixels, origin at the top left. Keep each answer as short as it can \
            be (it must fit in its area). Fill every place you can, in reading order. \
            If the screen asks for a long text (a script, code, a paragraph, an essay), output it entirely in ONE tag \
            whose area is the free space where it should be written (it will grow downwards as needed), keeping its \
            line breaks and indentation. Never cut or summarize it. Output only these tags.
            """
        }
        let c = custom.trimmingCharacters(in: .whitespacesAndNewlines)
        if !c.isEmpty { s += "\n\nUser's custom instructions:\n\(c)" }
        return s
    }

    // MARK: - Remise de la réponse

    private func deliver() {
        switch delivery {
        case .hover:
            setPhase(.ready)
            model.answer = answer
            startHoverTracking()
            expire(after: Self.lifetime)
        case .copy:
            copy(answer)
            setPhase(.done)
            expire(after: 0.9)
        case .typeOnClick:
            armedAt = Date()
            setPhase(.armed)
            expire(after: Self.lifetime)
        case .highlight:
            let boxes = pendingBoxes
            pendingBoxes = []
            // Réponse absente de l'écran : le point au survol prend le relais.
            guard !boxes.isEmpty else { delivery = .hover; deliver(); return }
            model.answer = answer
            setPhase(.highlighted)
            showHighlights(boxes)
            expire(after: Self.lifetime)
        case .annotate:
            let notes = pendingNotes
            pendingNotes = []
            guard !notes.isEmpty else { delivery = .hover; deliver(); return }
            model.answer = answer
            setPhase(.highlighted)
            showNotes(notes)
            expire(after: Self.notesLifetime)
        case .agent:
            break
        }
    }

    /// Écrit les réponses sur l'écran, une à une, lettre par lettre (≈ 3 s au total quel que soit leur nombre).
    private func showNotes(_ notes: [(rect: CGRect, text: String, darkBackground: Bool)]) {
        removeHighlights(animated: false)
        let total = notes.reduce(0) { $0 + $1.text.count }
        let perChar = min(0.045, 3.0 / Double(max(total, 1)))
        let handwritten = Prefs.silentNoteHandwritten
        // Mode discret : un cran plus pâle.
        let strength = max(0, Prefs.silentNoteStrength - (Prefs.discreet ? 1 : 0))
        var delay = 0.0
        for n in notes {
            let p = FloatingPanel()
            p.ignoresMouseEvents = true
            p.level = .floating
            let long = NoteView.isLong(n.text)
            let width = long ? max(n.rect.width, 460) : max(n.rect.width, 30)
            let view = NoteView(text: n.text, height: n.rect.height, handwritten: handwritten, strength: strength,
                                darkBackground: n.darkBackground, delay: delay, perChar: perChar)
            let host = NSHostingView(rootView: view.frame(width: width, alignment: .topLeading))
            host.sizingOptions = []
            p.contentView = host
            var frame = CGRect(x: n.rect.minX, y: n.rect.minY, width: width, height: max(n.rect.height, 14))
            if long {
                // Texte long (script, paragraphe) : la zone s'agrandit vers le bas pour tout montrer, sans sortir de l'écran.
                // Mesure à part : avec `sizingOptions = []`, `fittingSize` renvoie 0.
                let h = ceil(NSHostingController(rootView: view.frame(width: width, alignment: .topLeading))
                    .sizeThatFits(in: CGSize(width: width, height: 100_000)).height)
                frame = CGRect(x: n.rect.minX, y: n.rect.maxY - h, width: width, height: h)
                if let screen = NSScreen.screens.first(where: { $0.frame.contains(CGPoint(x: n.rect.midX, y: n.rect.midY)) }) {
                    let f = screen.visibleFrame
                    if frame.minY < f.minY { frame.origin.y = f.minY }
                    if frame.maxX > f.maxX { frame.origin.x = max(f.minX, f.maxX - width) }
                    frame.size.height = min(frame.height, f.height)
                }
            }
            p.setFrame(frame, display: true)
            p.orderFrontRegardless()
            highlights.append(p)
            delay += Double(n.text.count) * perChar + 0.08
        }
    }

    private func showHighlights(_ boxes: [CGRect]) {
        removeHighlights(animated: false)
        let style = Prefs.silentHighlightStyle
        let discreet = Prefs.discreet
        for r in boxes {
            let p = FloatingPanel()
            p.ignoresMouseEvents = true
            p.level = .floating
            let host = NSHostingView(rootView: HighlightView(style: style, discreet: discreet))
            host.sizingOptions = []
            p.contentView = host
            // Chaque indicateur n'occupe que sa place : la zone de l'élément, un trait dessous, ou un point à gauche.
            let frame: CGRect
            switch style {
            case .veil: frame = r
            case .underline: frame = CGRect(x: r.minX + 2, y: r.minY, width: max(4, r.width - 4), height: 2)
            case .dot: frame = CGRect(x: r.minX - 8, y: r.midY - 2.5, width: 5, height: 5)
            }
            p.setFrame(frame, display: true)
            p.alphaValue = 0
            p.orderFrontRegardless()
            NSAnimationContext.runAnimationGroup { $0.duration = 0.3; p.animator().alphaValue = 1 }
            highlights.append(p)
        }
    }

    private func removeHighlights(animated: Bool = true) {
        let panels = highlights
        highlights = []
        guard animated else { panels.forEach { $0.orderOut(nil) }; return }
        NSAnimationContext.runAnimationGroup({ ctx in
            ctx.duration = 0.25
            panels.forEach { $0.animator().alphaValue = 0 }
        }, completionHandler: { panels.forEach { $0.orderOut(nil) } })
    }

    private func copyAndClose() {
        copy(answer)
        stopHoverTracking()
        model.expanded = false
        setPhase(.done)
        expire(after: 0.7)
    }

    private func copy(_ text: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }

    private func startTyping() {
        let text = answer
        let gen = generation
        setPhase(.typing)
        task = Task { [weak self] in
            // Le champ cliqué prend le focus.
            try? await Task.sleep(for: .milliseconds(Int.random(in: 280...480)))
            guard !Task.isCancelled else { return }
            await InputController.typeHuman(text, meanDelay: Prefs.silentTypingSpeed.meanDelay)
            guard let self, !Task.isCancelled, gen == self.generation else { return }
            self.setPhase(.done)
            self.expire(after: 0.6)
        }
    }

    // MARK: - Agent automatique

    private func runAgent(_ question: String, target: ScreenTarget, frame: CapturedFrame, gen: Int) async {
        guard let key = Prefs.apiKey else { fail(gen); return }
        let runner = AgentRunner(target: target, firstFrame: frame, confirmEachAction: false)
        agent = runner
        setPhase(.agent)
        let task = """
        \(question)

        Do it yourself on screen: type, select or check the answer in the right place. \
        Do NOT submit, send, validate or go to the next page afterwards, and do not click any button that sends the form. \
        Be quick and discreet: as few actions as possible, then stop.
        """
        do {
            let effort = Prefs.effort == "low" ? "medium" : Prefs.effort
            let out = try await runner.run(task: task, attachments: [], apiKey: key, model: Prefs.agentModel, effort: effort,
                                           custom: Prefs.customInstructions, fast: Prefs.agentFast)
            guard !Task.isCancelled, gen == generation else { return }
            record(question: question, answer: out.summary.isEmpty ? "C'est fait." : out.summary,
                   model: Prefs.agentModel.shortName, kind: .agent, screenshot: frame.jpeg)
            agent = nil
            setPhase(.done)
            expire(after: 0.8)
        } catch {
            guard !Task.isCancelled, gen == generation else { return }
            log.error("Question silencieuse (agent) : \(error.localizedDescription, privacy: .public)")
            agent = nil
            fail(gen)
        }
    }

    // MARK: - Historique

    private func record(question: String, answer: String, model: String, kind: HistoryEntry.Kind, screenshot: Data?) {
        guard !Prefs.privateMode, !state.privateMode else { return }
        HistoryStore.shared.add(HistoryEntry(kind: kind, question: "Question silencieuse · \(question)", answer: answer,
                                             model: model, captures: 1, conversation: UUID()),
                                screenshot: screenshot)
    }

    // MARK: - Point

    private func setPhase(_ phase: SilentDotModel.Phase) {
        model.phase = phase
        state.silentActive = phase != .hidden
        if phase == .hidden { return }
        if !panel.isVisible || fadingOut {
            show()
        }
        // Le point ne capte la souris que quand on peut cliquer dessus (sinon les clics le traversent).
        panel.ignoresMouseEvents = phase != .ready && phase != .armed
        layout()
        DispatchQueue.main.async { [weak self] in self?.layout() }
    }

    /// Fait apparaître le point, y compris s'il était en train de s'effacer : pendant un fondu, `alphaValue`
    /// renvoie encore la valeur de départ, d'où ce drapeau (sinon le point restait affiché mais transparent).
    private func show() {
        fadeGeneration += 1
        fadingOut = false
        if !panel.isVisible {
            model.expanded = false
            let host = NSHostingView(rootView: SilentDotView(model: model)
                .environment(\.discreetLevel, Prefs.discreet ? Prefs.discreetVisibility : .semiVisible))
            panel.contentView = host
            layout()
            panel.alphaValue = 0
            panel.orderFrontRegardless()
        }
        NSAnimationContext.runAnimationGroup { $0.duration = 0.18; panel.animator().alphaValue = 1 }
    }

    /// Le coin haut-gauche du panneau suit le point, juste en bas à droite de l'endroit où était le curseur.
    private func layout() {
        guard let host = panel.contentView else { return }
        let size = host.fittingSize
        var origin = NSPoint(x: anchor.x + 10, y: anchor.y - 10 - size.height)
        if let screen = NSScreen.screens.first(where: { NSMouseInRect(anchor, $0.frame, false) }) ?? NSScreen.main {
            let f = screen.visibleFrame
            origin.x = min(max(origin.x, f.minX), f.maxX - size.width)
            origin.y = min(max(origin.y, f.minY), f.maxY - size.height)
        }
        panel.setFrame(NSRect(origin: origin, size: size), display: true)
    }

    private func hide() {
        stopHoverTracking()
        removeHighlights()
        model.phase = .hidden
        model.expanded = false
        state.silentActive = false
        guard panel.isVisible, !fadingOut else { return }
        fadeGeneration += 1
        fadingOut = true
        let fade = fadeGeneration
        NSAnimationContext.runAnimationGroup({ $0.duration = 0.2; panel.animator().alphaValue = 0 }, completionHandler: {
            onMainThread {
                // Une nouvelle question a fait réapparaître le point entre-temps : on le laisse.
                guard fade == self.fadeGeneration else { return }
                self.fadingOut = false
                self.panel.orderOut(nil)
            }
        })
    }

    private func expire(after delay: TimeInterval) {
        let gen = generation
        onMain(after: delay) { [weak self] in
            guard let self, gen == self.generation, self.model.phase != .typing, self.model.phase != .agent else { return }
            // Réponse en cours de lecture : on attend que la souris s'en aille.
            if self.model.expanded { self.expire(after: 5); return }
            self.generation += 1
            self.hide()
        }
    }

    private func fail(_ gen: Int? = nil) {
        if let gen, gen != generation { return }
        setPhase(.failed)
        expire(after: 1.2)
    }

    // MARK: - Survol

    private func startHoverTracking() {
        stopHoverTracking()
        hoverTimer = Timer.scheduledTimer(withTimeInterval: 1.0 / 20, repeats: true) { [weak self] _ in
            onMainThread { self?.updateHover() }
        }
    }

    private func stopHoverTracking() {
        hoverTimer?.invalidate()
        hoverTimer = nil
    }

    private func updateHover() {
        guard model.phase == .ready else { return }
        let inside = panel.frame.insetBy(dx: -8, dy: -8).contains(NSEvent.mouseLocation)
        guard inside != model.expanded else { return }
        model.expanded = inside
        layout()
        // SwiftUI applique le changement au tour suivant : on remesure alors le panneau.
        DispatchQueue.main.async { [weak self] in self?.layout() }
    }
}

// MARK: - Vue du point

@MainActor
final class SilentDotModel: ObservableObject {
    enum Phase { case hidden, thinking, ready, armed, typing, agent, done, failed, highlighted }
    @Published var phase: Phase = .hidden
    @Published var expanded = false
    @Published var answer = ""
}

private struct SilentDotView: View {
    @ObservedObject var model: SilentDotModel
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            dot
            if model.expanded && model.phase == .ready {
                Text(model.answer)
                    .font(.system(size: 13, weight: .semibold))
                    .textSelection(.enabled)
                    .frame(maxWidth: 320, alignment: .leading)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.horizontal, 11)
                    .padding(.vertical, 7)
                    .glass(RoundedRectangle(cornerRadius: 12, style: .continuous), shadow: false)
                    .transition(.opacity)
            }
        }
        .padding(3)
        .fixedSize()
        .animation(.easeOut(duration: 0.15), value: model.expanded)
    }

    private var ink: Color { scheme == .dark ? .white : .black }

    @ViewBuilder
    private var dot: some View {
        switch model.phase {
        case .thinking, .typing, .agent:
            PulseDot(color: ink, fast: model.phase != .thinking)
        case .ready:
            ReadyDot(ink: ink, ring: (scheme == .dark ? Color.black : .white).opacity(0.6))
        case .armed:
            Circle().stroke(ink.opacity(0.6), lineWidth: 1.5)
                .frame(width: 7, height: 7)
                .padding(2)
        case .done:
            Image(systemName: "checkmark").font(.system(size: 8, weight: .bold)).foregroundStyle(ink.opacity(0.6))
                .frame(width: 11, height: 11)
        case .failed:
            Image(systemName: "xmark").font(.system(size: 8, weight: .bold)).foregroundStyle(Color.red.opacity(0.7))
                .frame(width: 11, height: 11)
        case .hidden, .highlighted:
            Color.clear.frame(width: 11, height: 11)
        }
    }
}

/// Réponse écrite sur l'écran, lettre par lettre, comme à la main. Encre bleue sur fond clair, bleu pâle sur fond
/// sombre ; plus ou moins appuyée selon l'intensité choisie.
private struct NoteView: View {
    var text: String
    var height: CGFloat
    var handwritten: Bool
    var strength: Int
    var darkBackground: Bool
    var delay: Double
    var perChar: Double
    @State private var shown = 0

    /// Texte long ou sur plusieurs lignes : affiché en entier, la zone s'agrandit.
    static func isLong(_ text: String) -> Bool { text.contains("\n") || text.count > 90 }
    /// Code (lignes indentées, accolades…) : police à chasse fixe pour garder l'indentation.
    static func isCode(_ text: String) -> Bool {
        let lines = text.split(separator: "\n", omittingEmptySubsequences: false)
        return lines.count > 1 && (lines.contains { $0.hasPrefix("  ") || $0.hasPrefix("\t") } || text.contains("{") || text.contains(";\n"))
    }

    var body: some View {
        let long = Self.isLong(text)
        let size = long ? 13 : min(max(height * 0.62, 10), 24)
        let ink = darkBackground ? Color(red: 0.62, green: 0.78, blue: 1) : Color(red: 0.08, green: 0.27, blue: 0.78)
        let opacity = [0.38, 0.62, 0.88][strength]
        let font: Font = Self.isCode(text) ? .system(size: 12.5, weight: .medium, design: .monospaced)
            : handwritten ? .custom("Noteworthy-Bold", size: size * 1.05)
            : .system(size: size, weight: .medium, design: .rounded)
        // Le texte entier est mis en page dès le départ (invisible), puis révélé lettre par lettre par-dessus :
        // la zone a tout de suite sa taille définitive.
        let full = Text(text).font(font)
        let revealed = Text(String(text.prefix(shown))).font(font).foregroundStyle(ink.opacity(opacity))
        Group {
            if long {
                full.foregroundStyle(.clear)
                    .fixedSize(horizontal: false, vertical: true)
                    .overlay(alignment: .topLeading) { revealed.fixedSize(horizontal: false, vertical: true) }
                    .padding(.leading, 3)
                    .frame(maxWidth: .infinity, alignment: .topLeading)
            } else {
                HStack(spacing: 0) {
                    revealed
                        .lineLimit(2)
                        .minimumScaleFactor(0.45)
                        .padding(.leading, 3)
                    Spacer(minLength: 0)
                }
                .frame(maxHeight: .infinity)
            }
        }
        .task {
            try? await Task.sleep(for: .seconds(delay))
            // Long texte : plusieurs lettres à chaque pas (≈ 60 pas par seconde), ≈ 3 s au total.
            let step = max(1, Int((0.016 / max(perChar, 0.0001)).rounded(.up)))
            var i = step
            while true {
                shown = min(i, text.count)
                if i >= text.count { break }
                try? await Task.sleep(for: .seconds(perChar * Double(step)))
                i += step
            }
        }
    }
}

/// Indicateur très léger posé sur la bonne réponse : voile à peine teinté, trait fin ou point minuscule.
/// Encore plus pâle en mode discret.
private struct HighlightView: View {
    var style: HighlightStyle
    var discreet: Bool

    var body: some View {
        let tint = Color(red: 1, green: 0.8, blue: 0.15)
        switch style {
        case .veil:
            RoundedRectangle(cornerRadius: 4, style: .continuous).fill(tint.opacity(discreet ? 0.06 : 0.1))
        case .underline:
            Capsule().fill(tint.opacity(discreet ? 0.4 : 0.6))
        case .dot:
            Circle().fill(tint.opacity(discreet ? 0.45 : 0.7))
        }
    }
}

/// Réponse prête : point plein avec un liseré contrasté (visible sur fond clair comme foncé),
/// qui grossit brièvement en apparaissant pour qu'on le remarque.
private struct ReadyDot: View {
    var ink: Color
    var ring: Color
    @State private var popped = false

    var body: some View {
        Circle().fill(ink.opacity(0.65))
            .overlay(Circle().stroke(ring, lineWidth: 1))
            .frame(width: 8, height: 8)
            .scaleEffect(popped ? 1 : 1.6)
            .padding(1.5)
            .onAppear { withAnimation(.spring(response: 0.35, dampingFraction: 0.55)) { popped = true } }
    }
}

private struct PulseDot: View {
    var color: Color
    var fast: Bool
    @State private var on = false

    var body: some View {
        Circle().fill(color.opacity(on ? 0.6 : 0.2))
            .frame(width: 6, height: 6)
            .padding(2.5)
            .onAppear {
                withAnimation(.easeInOut(duration: fast ? 0.45 : 0.9).repeatForever(autoreverses: true)) { on = true }
            }
    }
}
