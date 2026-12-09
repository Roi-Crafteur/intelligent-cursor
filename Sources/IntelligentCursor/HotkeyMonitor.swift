import AppKit

/// Écoute le clavier de tout le système (event tap) pour le raccourci choisi.
///  • maintenu        → push-to-talk (début / fin / annulation)
///  • appui bref / double appui → barre de chat
///  • Échap (quand l'interface est visible) → fermer
/// Une combinaison avec touche est interceptée (elle n'atteint pas l'app au premier plan) ;
/// un raccourci « modificateurs seuls » laisse passer les événements et s'efface si ⌘C, ⌘-clic… sont utilisés.
///
/// L'event tap tourne sur son propre thread, jamais sur le thread principal : tant qu'il est actif, macOS
/// attend sa réponse avant de livrer chaque frappe à l'app au premier plan. Si l'interface se bloque ou plante,
/// le clavier du reste du système n'est donc jamais retenu. Les callbacks sont renvoyés sur le thread principal.
final class HotkeyMonitor: @unchecked Sendable {
    var onHoldStart: @MainActor () -> Void = {}
    var onHoldEnd: @MainActor () -> Void = {}
    var onHoldCancel: @MainActor () -> Void = {}
    var onTap: @MainActor () -> Void = {}
    /// Commande configurable reconnue (Réglages › Commandes).
    var onCommand: @MainActor (Command) -> Void = { _ in }
    var onMouseDown: @MainActor (NSPoint) -> Void = { _ in }

    /// Contextes actifs (mis à jour depuis le thread principal) : seules leurs commandes sont interceptées.
    var scopes: Set<CommandScope> {
        get { lock.withLock { _scopes } }
        set { lock.withLock { _scopes = newValue } }
    }

    static var isRecordingShortcut: Bool {
        get { recordingLock.withLock { _isRecording } }
        set { recordingLock.withLock { _isRecording = newValue } }
    }
    private static let recordingLock = NSLock()
    nonisolated(unsafe) private static var _isRecording = false

    private let lock = NSLock()
    private var _scopes: Set<CommandScope> = [.global]
    private var _tap: CFMachPort?
    private var source: CFRunLoopSource?
    private lazy var thread: TapThread = {
        let t = TapThread()
        t.name = "Intelligent Cursor — clavier"
        t.qualityOfService = .userInteractive
        t.start()
        return t
    }()

    /// Tout l'état du raccourci vit sur cette file (le callback du tap s'y exécute en synchrone).
    fileprivate let queue = DispatchQueue(label: "app.intelligentcursor.hotkeys", qos: .userInteractive)
    private var down = false
    private var polluted = false
    private var holding = false
    private var downAt: TimeInterval = 0
    private var lastTapAt: TimeInterval = 0
    private var holdWork: DispatchWorkItem?

    private let holdDelay: TimeInterval = 0.3
    private let tapMax: TimeInterval = 0.3
    private let doubleTapWindow: TimeInterval = 0.42

    static var isTrusted: Bool { AXIsProcessTrusted() }

    static func requestTrust() {
        let opts = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
        _ = AXIsProcessTrustedWithOptions(opts)
    }

    private var tap: CFMachPort? { lock.withLock { _tap } }
    var isRunning: Bool { tap != nil }

    @discardableResult
    func start() -> Bool {
        guard tap == nil else { return true }
        let types: [CGEventType] = [.keyDown, .keyUp, .flagsChanged, .leftMouseDown, .rightMouseDown, .otherMouseDown]
        let mask = types.reduce(CGEventMask(0)) { $0 | (CGEventMask(1) << $1.rawValue) }
        guard let tap = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap,
                                          options: .defaultTap, eventsOfInterest: mask,
                                          callback: hotkeyTapCallback,
                                          userInfo: Unmanaged.passUnretained(self).toOpaque())
        else {
            log.error("Event tap refusé (Accessibilité accordée : \(AXIsProcessTrusted(), privacy: .public))")
            return false
        }
        let src = CFMachPortCreateRunLoopSource(nil, tap, 0)
        let loop = thread.waitForRunLoop()
        lock.withLock { _tap = tap; source = src }
        CFRunLoopAddSource(loop, src, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        CFRunLoopWakeUp(loop)
        log.notice("Event tap actif (thread dédié)")
        return true
    }

    func stop() {
        let (tap, src) = lock.withLock { () -> (CFMachPort?, CFRunLoopSource?) in
            defer { _tap = nil; source = nil }
            return (_tap, source)
        }
        if let src { CFRunLoopRemoveSource(thread.waitForRunLoop(), src, .commonModes) }
        if let tap { CGEvent.tapEnable(tap: tap, enable: false) }
    }

    private func post(_ body: @escaping @MainActor () -> Void) { onMain(body) }

    /// Renvoie true pour avaler l'événement. Toujours appelé sur `queue`.
    fileprivate func handle(type: CGEventType, event: CGEvent) -> Bool {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            log.error("Event tap désactivé par macOS (\(type.rawValue, privacy: .public)) → réactivation")
            if let tap { CGEvent.tapEnable(tap: tap, enable: true) }
            return false
        }
        if Self.isRecordingShortcut { return false }
        // Événements envoyés par l'agent : on ne les interprète jamais comme venant de l'utilisateur.
        if event.getIntegerValueField(.eventSourceUserData) == InputController.marker { return false }

        let config = KeyConfig.shared
        let shortcut = config.trigger
        let now = ProcessInfo.processInfo.systemUptime
        let code = Int(event.getIntegerValueField(.keyboardEventKeycode))
        let flags = NSEvent.ModifierFlags(rawValue: UInt(event.flags.rawValue)).intersection(Shortcut.relevant)

        switch type {
        case .flagsChanged:
            return shortcut.isModifierOnly
                ? modifierChanged(shortcut, code: code, flags: flags, raw: event.flags.rawValue, now: now) : false

        case .keyDown:
            // Commandes configurables : seulement celles dont le contexte est actif.
            let active = scopes
            let raw = event.flags.rawValue
            for (command, binding) in config.bindings where active.contains(command.scope) {
                guard binding.matches(code: code, flags: flags, raw: raw, trigger: shortcut) else { continue }
                if down { pollute() }
                if event.getIntegerValueField(.keyboardEventAutorepeat) == 0 {
                    let cb = onCommand
                    post { cb(command) }
                }
                return true
            }
            if shortcut.isModifierOnly {
                if down { pollute() }
                return false
            }
            guard code == shortcut.keyCode, comboFlags(flags, for: shortcut) == shortcut.flags else {
                if down { pollute() }
                return false
            }
            if event.getIntegerValueField(.keyboardEventAutorepeat) != 0 || down { return true }
            press(now: now)
            return true

        case .keyUp:
            guard !shortcut.isModifierOnly, down, code == shortcut.keyCode else { return false }
            release(now: now, tapIsSingle: true)
            return true

        case .leftMouseDown, .rightMouseDown, .otherMouseDown:
            if down { pollute() }
            let cb = onMouseDown
            post { cb(NSEvent.mouseLocation) }
            return false

        default:
            return false
        }
    }

    /// Les flèches et touches F portent souvent le drapeau fn : on l'ignore s'il n'est pas demandé.
    private func comboFlags(_ flags: NSEvent.ModifierFlags, for s: Shortcut) -> NSEvent.ModifierFlags {
        s.flags.contains(.function) ? flags : flags.subtracting(.function)
    }

    private func modifierChanged(_ s: Shortcut, code: Int, flags: NSEvent.ModifierFlags,
                                 raw: UInt64, now: TimeInterval) -> Bool {
        let wanted = s.flags
        // Une seule touche modificatrice : on exige ce côté-là précisément, et pas l'autre.
        var sideOK = true
        if s.isSingleModifier, let key = s.modifierKeyCode, let bit = Shortcut.sideBits[key] {
            let otherBit = Shortcut.twin[key].flatMap { Shortcut.sideBits[$0] } ?? 0
            sideOK = raw & bit != 0 && raw & otherBit == 0
        }
        if !down {
            guard flags == wanted, sideOK else { return false }
            if s.isSingleModifier, let key = s.modifierKeyCode, Shortcut.sideBits[key] != nil, code != key { return false }
            press(now: now)
        } else if !flags.isSuperset(of: wanted) || (s.isSingleModifier && !sideHeld(s, raw: raw)) {
            release(now: now, tapIsSingle: false)
        } else if flags != wanted || !sideOK {
            pollute()
        }
        return false
    }

    private func sideHeld(_ s: Shortcut, raw: UInt64) -> Bool {
        guard let key = s.modifierKeyCode, let bit = Shortcut.sideBits[key] else { return true }
        return raw & bit != 0
    }

    private func press(now: TimeInterval) {
        down = true
        polluted = false
        downAt = now
        holdWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self, self.down, !self.polluted else { return }
            self.holding = true
            self.lastTapAt = 0
            log.notice("maintien détecté → écoute")
            self.post(self.onHoldStart)
        }
        holdWork = work
        queue.asyncAfter(deadline: .now() + holdDelay, execute: work)
    }

    private func pollute() {
        polluted = true
        holdWork?.cancel()
        lastTapAt = 0
        if holding {
            holding = false
            post(onHoldCancel)
        }
    }

    private func release(now: TimeInterval, tapIsSingle: Bool) {
        down = false
        holdWork?.cancel()
        if holding {
            holding = false
            post(onHoldEnd)
            return
        }
        guard !polluted, now - downAt < tapMax else { lastTapAt = 0; return }
        if tapIsSingle { log.notice("appui bref → barre"); post(onTap); return }
        if lastTapAt > 0, now - lastTapAt < doubleTapWindow {
            lastTapAt = 0
            log.notice("double appui → barre")
            post(onTap)
        } else {
            lastTapAt = now
        }
    }
}

/// Thread dont la seule tâche est de faire tourner la boucle d'événements de l'event tap.
private final class TapThread: Thread, @unchecked Sendable {
    private let ready = DispatchSemaphore(value: 0)
    private var loop: CFRunLoop?

    override func main() {
        loop = CFRunLoopGetCurrent()
        // Un port factice garde la boucle en vie même sans source.
        RunLoop.current.add(NSMachPort(), forMode: .default)
        ready.signal()
        while true { _ = CFRunLoopRunInMode(.defaultMode, 3600, false) }
    }

    func waitForRunLoop() -> CFRunLoop {
        if let loop { return loop }
        ready.wait()
        ready.signal()
        return loop!
    }
}

private func hotkeyTapCallback(proxy: CGEventTapProxy, type: CGEventType, event: CGEvent,
                               refcon: UnsafeMutableRawPointer?) -> Unmanaged<CGEvent>? {
    guard let refcon else { return Unmanaged.passUnretained(event) }
    let monitor = Unmanaged<HotkeyMonitor>.fromOpaque(refcon).takeUnretainedValue()
    let swallow = monitor.queue.sync { monitor.handle(type: type, event: event) }
    return swallow ? nil : Unmanaged.passUnretained(event)
}
