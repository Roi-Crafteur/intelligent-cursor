import AppKit
import SwiftUI

/// Petit message éphémère près du curseur (ex. « Humanize activé »), sans prendre le clavier ni la souris.
@MainActor
enum Toast {
    private static let panel: FloatingPanel = {
        let p = FloatingPanel()
        p.ignoresMouseEvents = true
        p.level = .popUpMenu
        return p
    }()
    private static var generation = 0

    static func show(_ text: String, symbol: String, duration: TimeInterval = 1.3) {
        generation += 1
        let gen = generation
        let host = NSHostingView(rootView: ToastView(text: text, symbol: symbol))
        let size = host.fittingSize
        host.frame = NSRect(origin: .zero, size: size)
        panel.contentView = host
        let m = NSEvent.mouseLocation
        panel.setFrame(NSRect(x: m.x + 16, y: m.y - size.height - 16, width: size.width, height: size.height), display: true)
        panel.alphaValue = 0
        panel.orderFrontRegardless()
        NSAnimationContext.runAnimationGroup { $0.duration = 0.15; panel.animator().alphaValue = 1 }
        onMain(after: duration) {
            guard gen == generation else { return }
            NSAnimationContext.runAnimationGroup({ $0.duration = 0.25; panel.animator().alphaValue = 0 }, completionHandler: {
                onMainThread { if gen == generation { panel.orderOut(nil) } }
            })
        }
    }
}

private struct ToastView: View {
    var text: String
    var symbol: String

    var body: some View {
        Label(text, systemImage: symbol)
            .font(.system(size: 12.5, weight: .semibold))
            .lineLimit(4)
            .frame(width: text.count > 48 ? 340 : nil, alignment: .leading)
            .fixedSize(horizontal: text.count <= 48, vertical: true)
            .padding(.horizontal, 13)
            .padding(.vertical, 8)
            .glass(Capsule(), shadow: false)
            .padding(6)
            .fixedSize()
    }
}
