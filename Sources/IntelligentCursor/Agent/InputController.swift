import AppKit
import Carbon.HIToolbox

/// Pilote la souris et le clavier du Mac (événements CGEvent).
/// Coordonnées : espace global CoreGraphics (origine en haut à gauche de l'écran principal).
/// Chaque événement envoyé est marqué, pour que notre propre écoute clavier l'ignore.
@MainActor
enum InputController {
    nonisolated static let marker: Int64 = 0x1CA6E7
    private static let source = CGEventSource(stateID: .hidSystemState)

    enum InputError: LocalizedError {
        case unknownKey(String)
        var errorDescription: String? {
            switch self {
            case .unknownKey(let k): return "Unknown key name: \(k)"
            }
        }
    }

    // MARK: Souris

    static var cursorLocation: CGPoint { CGEvent(source: nil)?.location ?? .zero }

    static func move(to p: CGPoint) async {
        post(CGEvent(mouseEventSource: source, mouseType: .mouseMoved, mouseCursorPosition: p, mouseButton: .left))
        try? await Task.sleep(for: .milliseconds(40))
    }

    static func click(_ button: CGMouseButton, at p: CGPoint?, count: Int, flags: CGEventFlags) async {
        let pt = p ?? cursorLocation
        if p != nil { await move(to: pt) }
        let (down, up) = types(for: button)
        for i in 1...max(count, 1) {
            let d = CGEvent(mouseEventSource: source, mouseType: down, mouseCursorPosition: pt, mouseButton: button)
            d?.setIntegerValueField(.mouseEventClickState, value: Int64(i))
            d?.flags = flags
            post(d)
            try? await Task.sleep(for: .milliseconds(20))
            let u = CGEvent(mouseEventSource: source, mouseType: up, mouseCursorPosition: pt, mouseButton: button)
            u?.setIntegerValueField(.mouseEventClickState, value: Int64(i))
            u?.flags = flags
            post(u)
            try? await Task.sleep(for: .milliseconds(50))
        }
    }

    static func leftButton(down: Bool) {
        let pt = cursorLocation
        post(CGEvent(mouseEventSource: source, mouseType: down ? .leftMouseDown : .leftMouseUp,
                     mouseCursorPosition: pt, mouseButton: .left))
    }

    static func drag(from a: CGPoint, to b: CGPoint, flags: CGEventFlags) async {
        await move(to: a)
        let d = CGEvent(mouseEventSource: source, mouseType: .leftMouseDown, mouseCursorPosition: a, mouseButton: .left)
        d?.flags = flags
        post(d)
        let steps = 16
        for i in 1...steps {
            let t = CGFloat(i) / CGFloat(steps)
            let p = CGPoint(x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t)
            let e = CGEvent(mouseEventSource: source, mouseType: .leftMouseDragged, mouseCursorPosition: p, mouseButton: .left)
            e?.flags = flags
            post(e)
            try? await Task.sleep(for: .milliseconds(12))
        }
        let u = CGEvent(mouseEventSource: source, mouseType: .leftMouseUp, mouseCursorPosition: b, mouseButton: .left)
        u?.flags = flags
        post(u)
        try? await Task.sleep(for: .milliseconds(40))
    }

    static func scroll(at p: CGPoint?, direction: String, amount: Int, flags: CGEventFlags) async {
        if let p { await move(to: p) }
        let lines = Int32(max(amount, 1)) * 3
        var dy: Int32 = 0, dx: Int32 = 0
        switch direction {
        case "up": dy = lines
        case "down": dy = -lines
        case "left": dx = lines
        case "right": dx = -lines
        default: break
        }
        let e = CGEvent(scrollWheelEvent2Source: source, units: .line, wheelCount: 2, wheel1: dy, wheel2: dx, wheel3: 0)
        e?.flags = flags
        post(e)
        try? await Task.sleep(for: .milliseconds(60))
    }

    // MARK: Clavier

    /// Tape du texte tel quel (indépendant de la disposition du clavier).
    static func type(_ text: String) async {
        for line in text.split(separator: "\n", omittingEmptySubsequences: false).enumerated() {
            if line.offset > 0 { try? await press(keyCode: CGKeyCode(kVK_Return), flags: []) }
            let utf16 = Array(String(line.element).utf16)
            var i = 0
            while i < utf16.count {
                let chunk = Array(utf16[i..<min(i + 16, utf16.count)])
                for down in [true, false] {
                    let e = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: down)
                    e?.keyboardSetUnicodeString(stringLength: chunk.count, unicodeString: chunk)
                    post(e)
                }
                i += 16
                try? await Task.sleep(for: .milliseconds(12))
            }
        }
    }

    /// Frappe « humaine » : caractère par caractère, rythme irrégulier, petites pauses après les espaces
    /// et la ponctuation, et de temps en temps une pause plus longue. Retour à la ligne : Maj+↩ (n'envoie pas).
    static func typeHuman(_ text: String, meanDelay: Double) async {
        for ch in text {
            if Task.isCancelled { return }
            if ch == "\n" || ch == "\r\n" || ch == "\r" {
                try? await press(keyCode: CGKeyCode(kVK_Return), flags: .maskShift)
            } else {
                let utf16 = Array(String(ch).utf16)
                for down in [true, false] {
                    let e = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: down)
                    e?.keyboardSetUnicodeString(stringLength: utf16.count, unicodeString: utf16)
                    post(e)
                    if down { try? await Task.sleep(for: .milliseconds(Int.random(in: 15...40))) }
                }
            }
            var delay = meanDelay * Double.random(in: 0.55...1.5)
            if ch == " " { delay *= Double.random(in: 1.0...1.5) }
            if ".,;:!?".contains(ch) { delay += meanDelay * Double.random(in: 1.2...3.0) }
            if Int.random(in: 0..<45) == 0 { delay += Double.random(in: 250...800) }
            try? await Task.sleep(for: .milliseconds(Int(delay)))
        }
    }

    /// Tape du texte en appuyant sur les vraies touches (avec Maj / Option envoyées comme touches) :
    /// indispensable pour les machines virtuelles et les bureaux à distance, qui ignorent le texte « inséré ».
    static func typeKeys(_ text: String) async {
        for ch in text {
            if Task.isCancelled { return }
            switch ch {
            case "\n", "\r\n", "\r": await stroke(CGKeyCode(kVK_Return), flags: [])
            case "\t": await stroke(CGKeyCode(kVK_Tab), flags: [])
            default:
                if let k = keyMap[ch] {
                    await stroke(k.code, flags: k.flags)
                    // Touche morte (^, ¨, `…) : une espace pour obtenir le caractère seul.
                    if k.dead { await stroke(CGKeyCode(kVK_Space), flags: []) }
                } else {
                    await type(String(ch)) // absent de la disposition : inséré tel quel
                }
            }
        }
    }

    /// Une frappe avec ses modificateurs enfoncés puis relâchés comme de vraies touches.
    private static func stroke(_ code: CGKeyCode, flags: CGEventFlags) async {
        var mods: [(CGKeyCode, CGEventFlags)] = []
        if flags.contains(.maskShift) { mods.append((CGKeyCode(kVK_Shift), .maskShift)) }
        if flags.contains(.maskAlternate) { mods.append((CGKeyCode(kVK_Option), .maskAlternate)) }
        var held: CGEventFlags = []
        for (key, flag) in mods {
            held.insert(flag)
            let e = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: true)
            e?.flags = held
            post(e)
            try? await Task.sleep(for: .milliseconds(6))
        }
        let d = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: true)
        d?.flags = held
        post(d)
        try? await Task.sleep(for: .milliseconds(12))
        let u = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: false)
        u?.flags = held
        post(u)
        for (key, flag) in mods.reversed() {
            try? await Task.sleep(for: .milliseconds(6))
            held.remove(flag)
            let e = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: false)
            e?.flags = held
            post(e)
        }
        try? await Task.sleep(for: .milliseconds(18))
    }

    /// Caractère → touche + modificateurs (aucun, Maj, Option, Maj+Option) pour la disposition active.
    private static let keyMap: [Character: (code: CGKeyCode, flags: CGEventFlags, dead: Bool)] = {
        var map: [Character: (code: CGKeyCode, flags: CGEventFlags, dead: Bool)] = [:]
        guard let src = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue(),
              let ptr = TISGetInputSourceProperty(src, kTISPropertyUnicodeKeyLayoutData) else { return map }
        let data = Unmanaged<CFData>.fromOpaque(ptr).takeUnretainedValue() as Data
        let combos: [(UInt32, CGEventFlags)] = [
            (0, []),
            (UInt32(shiftKey >> 8) & 0xFF, .maskShift),
            (UInt32(optionKey >> 8) & 0xFF, .maskAlternate),
            (UInt32((shiftKey | optionKey) >> 8) & 0xFF, [.maskShift, .maskAlternate]),
        ]
        data.withUnsafeBytes { raw in
            guard let layout = raw.bindMemory(to: UCKeyboardLayout.self).baseAddress else { return }
            for (mods, flags) in combos {
                for code in 0..<128 where !(65...92).contains(code) { // pas le pavé numérique
                    var dead: UInt32 = 0
                    var chars = [UniChar](repeating: 0, count: 4)
                    var len = 0
                    guard UCKeyTranslate(layout, UInt16(code), UInt16(kUCKeyActionDown), mods, UInt32(LMGetKbdType()),
                                         OptionBits(kUCKeyTranslateNoDeadKeysBit), &dead, 4, &len, &chars) == noErr,
                          len == 1, let c = String(utf16CodeUnits: chars, count: len).first,
                          !c.isWhitespace || c == " " else { continue }
                    // Même touche sans « pas de touches mortes » : rien produit → c'est une touche morte.
                    var dead2: UInt32 = 0, len2 = 0
                    var chars2 = [UniChar](repeating: 0, count: 4)
                    _ = UCKeyTranslate(layout, UInt16(code), UInt16(kUCKeyActionDown), mods, UInt32(LMGetKbdType()),
                                       0, &dead2, 4, &len2, &chars2)
                    let isDead = len2 == 0 && dead2 != 0
                    if let existing = map[c], !(existing.dead && !isDead) { continue }
                    map[c] = (CGKeyCode(code), flags, isDead)
                }
            }
        }
        return map
    }()

    /// Appuie sur une touche ou une combinaison : "Return", "super+c", "ctrl+shift+Tab"…
    static func key(_ combo: String, repeat count: Int = 1) async throws {
        let (code, flags) = try parse(combo)
        for _ in 0..<max(1, min(count, 100)) {
            try await press(keyCode: code, flags: flags)
        }
    }

    static func hold(_ combo: String, seconds: Double) async throws {
        let (code, flags) = try parse(combo)
        let d = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: true)
        d?.flags = flags
        post(d)
        try? await Task.sleep(for: .seconds(min(seconds, 30)))
        let u = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: false)
        u?.flags = flags
        post(u)
    }

    static func modifierFlags(_ text: String?) -> CGEventFlags {
        guard let text, !text.isEmpty else { return [] }
        var f: CGEventFlags = []
        for part in text.lowercased().split(separator: "+") {
            if let m = modifiers[String(part).trimmingCharacters(in: .whitespaces)] { f.insert(m) }
        }
        return f
    }

    private static func press(keyCode: CGKeyCode, flags: CGEventFlags) async throws {
        let d = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: true)
        d?.flags = flags
        post(d)
        try? await Task.sleep(for: .milliseconds(15))
        let u = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: false)
        u?.flags = flags
        post(u)
        try? await Task.sleep(for: .milliseconds(35))
    }

    private static let modifiers: [String: CGEventFlags] = [
        "ctrl": .maskControl, "control": .maskControl,
        "shift": .maskShift,
        "alt": .maskAlternate, "option": .maskAlternate, "opt": .maskAlternate,
        "super": .maskCommand, "cmd": .maskCommand, "command": .maskCommand, "meta": .maskCommand, "win": .maskCommand,
        "fn": .maskSecondaryFn,
    ]

    private static let named: [String: Int] = [
        "return": kVK_Return, "enter": kVK_Return, "kp_enter": kVK_ANSI_KeypadEnter,
        "tab": kVK_Tab, "space": kVK_Space, "backspace": kVK_Delete, "delete": kVK_ForwardDelete,
        "escape": kVK_Escape, "esc": kVK_Escape,
        "left": kVK_LeftArrow, "right": kVK_RightArrow, "up": kVK_UpArrow, "down": kVK_DownArrow,
        "home": kVK_Home, "end": kVK_End, "page_up": kVK_PageUp, "prior": kVK_PageUp,
        "page_down": kVK_PageDown, "next": kVK_PageDown,
        "f1": kVK_F1, "f2": kVK_F2, "f3": kVK_F3, "f4": kVK_F4, "f5": kVK_F5, "f6": kVK_F6,
        "f7": kVK_F7, "f8": kVK_F8, "f9": kVK_F9, "f10": kVK_F10, "f11": kVK_F11, "f12": kVK_F12,
    ]

    private static func parse(_ combo: String) throws -> (CGKeyCode, CGEventFlags) {
        let parts = combo.split(separator: "+").map { String($0).trimmingCharacters(in: .whitespaces) }
        guard let keyName = parts.last, !keyName.isEmpty else { throw InputError.unknownKey(combo) }
        var flags: CGEventFlags = []
        for m in parts.dropLast() {
            guard let f = modifiers[m.lowercased()] else { throw InputError.unknownKey(m) }
            flags.insert(f)
        }
        if let code = named[keyName.lowercased()] { return (CGKeyCode(code), flags) }
        if keyName.count == 1, let ch = keyName.lowercased().first {
            if let code = layout.plain[ch] { return (code, flags) }
            if let code = layout.shifted[Character(keyName)] { return (code, flags.union(.maskShift)) }
        }
        throw InputError.unknownKey(keyName)
    }

    /// Correspondance caractère → touche pour la disposition de clavier active (AZERTY, QWERTY…).
    private static let layout: (plain: [Character: CGKeyCode], shifted: [Character: CGKeyCode]) = {
        var plain: [Character: CGKeyCode] = [:], shifted: [Character: CGKeyCode] = [:]
        guard let src = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue(),
              let ptr = TISGetInputSourceProperty(src, kTISPropertyUnicodeKeyLayoutData) else { return (plain, shifted) }
        let data = Unmanaged<CFData>.fromOpaque(ptr).takeUnretainedValue() as Data
        data.withUnsafeBytes { raw in
            guard let layout = raw.bindMemory(to: UCKeyboardLayout.self).baseAddress else { return }
            for code in 0..<128 {
                for shift in [false, true] {
                    var dead: UInt32 = 0
                    var chars = [UniChar](repeating: 0, count: 4)
                    var len = 0
                    let mods: UInt32 = shift ? UInt32(shiftKey >> 8) & 0xFF : 0
                    let status = UCKeyTranslate(layout, UInt16(code), UInt16(kUCKeyActionDown), mods,
                                                UInt32(LMGetKbdType()), OptionBits(kUCKeyTranslateNoDeadKeysBit),
                                                &dead, 4, &len, &chars)
                    guard status == noErr, len == 1, let c = String(utf16CodeUnits: chars, count: len).first else { continue }
                    if shift { if shifted[c] == nil { shifted[c] = CGKeyCode(code) } }
                    else { if plain[c] == nil { plain[c] = CGKeyCode(code) } }
                }
            }
        }
        return (plain, shifted)
    }()

    private static func types(for b: CGMouseButton) -> (CGEventType, CGEventType) {
        switch b {
        case .left: return (.leftMouseDown, .leftMouseUp)
        case .right: return (.rightMouseDown, .rightMouseUp)
        default: return (.otherMouseDown, .otherMouseUp)
        }
    }

    private static func post(_ e: CGEvent?) {
        guard let e else { return }
        e.setIntegerValueField(.eventSourceUserData, value: marker)
        e.post(tap: .cghidEventTap)
    }
}
