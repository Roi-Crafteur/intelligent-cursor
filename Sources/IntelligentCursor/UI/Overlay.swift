import AppKit
import SwiftUI

/// Panneau flottant transparent, au-dessus de tout, sur tous les Spaces, invisible des captures.
final class FloatingPanel: NSPanel {
    init() {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 10, height: 10),
                   styleMask: [.borderless, .nonactivatingPanel],
                   backing: .buffered, defer: false)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = false
        level = .statusBar
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        hidesOnDeactivate = false
        isReleasedWhenClosed = false
        // Les boutons ne prennent pas le clavier ; seul un champ de texte le fait.
        becomesKeyOnlyIfNeeded = true
        sharingType = .none
        animationBehavior = .none
    }

    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
}

/// Grand panneau transparent fixe, dont un coin intérieur est posé sur la pointe de la souris.
/// Le panneau ne capte la souris que là où il y a réellement du contenu.
@MainActor
final class OverlayController {
    static let size = CGSize(width: 640, height: 780)
    static let inset: CGFloat = 44

    let panel = FloatingPanel()
    private let state: AppState
    private var anchor = NSPoint.zero
    private var follow = false
    private var interactive = false
    private var contentRect = CGRect.zero
    private var timer: Timer?
    private var hideGeneration = 0
    /// Bulle traversante : elle ne capte la souris que si elle a le clavier ou si ⌥ est maintenu.
    private var clickThrough = true

    init(state: AppState, actions: HUDActions) {
        self.state = state
        let root = HUDView(state: state, actions: actions) { [weak self] r in self?.contentRect = r }
        let host = NSHostingView(rootView: root)
        host.sizingOptions = []
        panel.setContentSize(Self.size)
        host.frame = NSRect(origin: .zero, size: Self.size)
        panel.contentView = host
    }

    var isVisible: Bool { panel.isVisible }
    var isMeasured: Bool { contentRect.width > 2 && contentRect.height > 2 }
    /// Pendant une action de l'agent : les clics traversent la bulle.
    var passThrough = false {
        didSet { if passThrough { panel.ignoresMouseEvents = true } }
    }

    func present(following: Bool, interactive: Bool, key: Bool = false) {
        hideGeneration += 1
        anchor = NSEvent.mouseLocation
        follow = following
        self.interactive = interactive
        clickThrough = Prefs.clickThrough
        panel.ignoresMouseEvents = true
        layout()
        if key { panel.makeKeyAndOrderFront(nil) } else { panel.orderFrontRegardless() }
        startTimer()
    }

    /// Fige la position et rend la bulle cliquable (fin de l'écoute).
    func open(key: Bool) {
        follow = false
        interactive = true
        if key { panel.makeKeyAndOrderFront(nil) }
    }

    func makeKey() { panel.makeKeyAndOrderFront(nil) }

    /// Rend le clavier à l'app au premier plan (sinon les frappes de l'agent iraient dans la bulle).
    func releaseKey() {
        guard panel.isKeyWindow else { return }
        panel.orderOut(nil)
        panel.orderFrontRegardless()
    }

    func hide() {
        follow = false
        interactive = false
        panel.ignoresMouseEvents = true
        hideGeneration += 1
        let gen = hideGeneration
        // Laisse l'animation de fermeture se jouer.
        onMain(after: 0.35) { [weak self] in
            do {
                guard let self, gen == self.hideGeneration else { return }
                self.timer?.invalidate()
                self.timer = nil
                self.panel.orderOut(nil)
            }
        }
    }

    /// Le point (coordonnées écran) est-il sur du contenu visible ?
    func contains(_ p: NSPoint) -> Bool {
        guard panel.isVisible, contentRect.width > 2 else { return false }
        let f = panel.frame
        let r = NSRect(x: f.minX + contentRect.minX, y: f.maxY - contentRect.maxY,
                       width: contentRect.width, height: contentRect.height)
        return r.insetBy(dx: -4, dy: -4).contains(p)
    }

    private func startTimer() {
        guard timer == nil else { return }
        // Minuteur ajouté au mode « common » pour continuer pendant le suivi de la souris et les menus.
        let t = Timer(timeInterval: 1.0 / 60.0, repeats: true) { [weak self] _ in
            onMainThread { self?.tick() }
        }
        RunLoop.main.add(t, forMode: .common)
        timer = t
    }

    private func tick() {
        let m = NSEvent.mouseLocation
        if follow && m != anchor {
            anchor = m
            layout()
        }
        // Tant que la bulle laisse passer la souris, la page dessous continue de voir le curseur
        // (survol, menus au survol, « souris sur la page »…). ⌥ ou le clavier dans la barre la rendent cliquable.
        // Bouton enfoncé hors de la bulle (fichiers glissés depuis le Finder) : elle doit pouvoir les recevoir.
        let dragging = state.canType && !panel.isKeyWindow && NSEvent.pressedMouseButtons & 1 != 0
        let clickable = !clickThrough || panel.isKeyWindow || NSEvent.modifierFlags.contains(.option) || dragging
        if interactive && state.bubbleClickable != clickable { state.bubbleClickable = clickable }
        let wantsMouse = interactive && !passThrough && clickable && contains(m)
        if panel.ignoresMouseEvents == wantsMouse { panel.ignoresMouseEvents = !wantsMouse }
    }

    private func layout() {
        let a = anchor
        let screen = NSScreen.screens.first { NSMouseInRect(a, $0.frame, false) } ?? NSScreen.main
        let vf = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let left = a.x + HUDMetrics.normal.width + 24 > vf.maxX
        let up = a.y - 500 < vf.minY
        if state.growsLeft != left { state.growsLeft = left }
        if state.growsUp != up { state.growsUp = up }

        let W = Self.size.width, H = Self.size.height, P = Self.inset
        let x = left ? a.x + P - W : a.x - P
        let y = up ? a.y - P : a.y + P - H
        panel.setFrameOrigin(NSPoint(x: x, y: y))
    }
}

// MARK: - Pointeur compagnon

/// Flèche lumineuse qui vole jusqu'aux éléments que Claude veut montrer.
@MainActor
final class PointerController {
    private let panel = FloatingPanel()
    private let state = PointerState()
    private var queue: [(CGPoint, String)] = []
    private var busy = false
    private var generation = 0
    private static let size = CGSize(width: 320, height: 90)
    private static let tip = CGPoint(x: 14, y: 14)   // position de la pointe dans la vue (haut-gauche)

    init() {
        panel.ignoresMouseEvents = true
        panel.level = .popUpMenu
        panel.contentView = NSHostingView(rootView: PointerView(state: state))
    }

    func enqueue(_ point: CGPoint, label: String) {
        queue.append((point, label))
        if !busy { next() }
    }

    func hide() {
        generation += 1
        queue.removeAll()
        busy = false
        panel.orderOut(nil)
    }

    private func frame(tipAt p: CGPoint) -> NSRect {
        NSRect(x: p.x - Self.tip.x, y: p.y + Self.tip.y - Self.size.height,
               width: Self.size.width, height: Self.size.height)
    }

    private func next() {
        guard !queue.isEmpty else { busy = false; return }
        busy = true
        let (target, label) = queue.removeFirst()
        let gen = generation

        if !panel.isVisible {
            panel.setFrame(frame(tipAt: NSEvent.mouseLocation), display: false)
            panel.alphaValue = 0
            panel.orderFrontRegardless()
        }
        state.label = ""

        NSAnimationContext.runAnimationGroup({ ctx in
            ctx.duration = 0.75
            ctx.timingFunction = CAMediaTimingFunction(controlPoints: 0.2, 0.85, 0.25, 1.0)
            panel.animator().alphaValue = 1
            panel.animator().setFrame(frame(tipAt: target), display: true)
        }, completionHandler: { [weak self] in
            onMainThread {
                guard let self, gen == self.generation else { return }
                withAnimation(.spring(response: 0.35, dampingFraction: 0.75)) { self.state.label = label }
                self.state.arrivals += 1
                onMain(after: 1.8) { [weak self] in
                    guard let self, gen == self.generation else { return }
                    self.next()
                }
            }
        })
    }
}

struct PointerView: View {
    @ObservedObject var state: PointerState
    @State private var ring: CGFloat = 0

    var body: some View {
        ZStack(alignment: .topLeading) {
            // Onde à l'arrivée
            Circle()
                .stroke(Palette.accent.opacity(1 - ring), lineWidth: 2)
                .frame(width: 10 + ring * 46, height: 10 + ring * 46)
                .position(x: 14, y: 14)

            CursorArrow()
                .fill(LinearGradient(colors: [Palette.aurora[0], Palette.aurora[1], Palette.aurora[2]],
                                     startPoint: .topLeading, endPoint: .bottomTrailing))
                .overlay(CursorArrow().stroke(.white, style: StrokeStyle(lineWidth: 1.6, lineJoin: .round)))
                .frame(width: 22, height: 28)
                .shadow(color: Palette.aurora[1].opacity(0.8), radius: 8)
                .shadow(color: .black.opacity(0.3), radius: 2, y: 1)
                .offset(x: 14, y: 14)

            if !state.label.isEmpty {
                Text(state.label)
                    .font(.system(size: 12.5, weight: .semibold))
                    .padding(.horizontal, 11)
                    .padding(.vertical, 6)
                    .glass(radius: 14)
                    .offset(x: 38, y: 38)
                    .transition(.scale(scale: 0.5, anchor: .topLeading).combined(with: .opacity))
            }
        }
        .frame(width: 320, height: 90, alignment: .topLeading)
        .onChange(of: state.arrivals) { _, _ in
            ring = 0
            withAnimation(.easeOut(duration: 0.9)) { ring = 1 }
        }
    }
}

/// Forme de flèche de souris, pointe en (0,0).
struct CursorArrow: Shape {
    func path(in r: CGRect) -> Path {
        let w = r.width, h = r.height
        var p = Path()
        p.move(to: CGPoint(x: r.minX, y: r.minY))
        p.addLine(to: CGPoint(x: r.minX, y: r.minY + h * 0.86))
        p.addLine(to: CGPoint(x: r.minX + w * 0.30, y: r.minY + h * 0.64))
        p.addLine(to: CGPoint(x: r.minX + w * 0.50, y: r.minY + h * 1.0))
        p.addLine(to: CGPoint(x: r.minX + w * 0.68, y: r.minY + h * 0.92))
        p.addLine(to: CGPoint(x: r.minX + w * 0.48, y: r.minY + h * 0.57))
        p.addLine(to: CGPoint(x: r.minX + w * 0.95, y: r.minY + h * 0.57))
        p.closeSubpath()
        return p
    }
}
