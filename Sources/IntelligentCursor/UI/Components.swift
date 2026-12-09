import SwiftUI

enum Palette {
    static let aurora: [Color] = [
        Color(red: 0.36, green: 0.55, blue: 1.00),
        Color(red: 0.62, green: 0.40, blue: 1.00),
        Color(red: 1.00, green: 0.42, blue: 0.72),
        Color(red: 1.00, green: 0.70, blue: 0.38),
        Color(red: 0.30, green: 0.85, blue: 0.95),
        Color(red: 0.36, green: 0.55, blue: 1.00),
    ]
    static let accent = Color(red: 0.55, green: 0.45, blue: 1.0)
}

/// L'orbe animé : il respire au repos, pulse avec la voix, tourne vite quand il réfléchit.
struct Orb: View {
    var size: CGFloat = 26
    var speed: Double = 0.25          // tours par seconde
    var level: CGFloat = 0            // 0…1, niveau du micro

    var body: some View {
        TimelineView(.animation) { ctx in
            let t = ctx.date.timeIntervalSinceReferenceDate
            let angle = Angle.degrees((t * speed * 360).truncatingRemainder(dividingBy: 360))
            let breathe = 1 + 0.05 * sin(t * 2.2) + level * 0.35
            ZStack {
                Circle()
                    .fill(AngularGradient(colors: Palette.aurora, center: .center, angle: angle))
                    .blur(radius: size * 0.32)
                    .opacity(0.9)
                    .scaleEffect(breathe * 1.15)
                Circle()
                    .fill(AngularGradient(colors: Palette.aurora, center: .center, angle: -angle))
                    .overlay(
                        Circle().fill(
                            RadialGradient(colors: [.white.opacity(0.95), .white.opacity(0)],
                                           center: UnitPoint(x: 0.38, y: 0.32),
                                           startRadius: 0, endRadius: size * 0.45))
                    )
                    .overlay(Circle().strokeBorder(.white.opacity(0.55), lineWidth: 0.8))
                    .scaleEffect(breathe)
            }
            .frame(width: size, height: size)
        }
    }
}

/// Barres de niveau sonore pendant l'écoute.
struct Waveform: View {
    var levels: [CGFloat]

    var body: some View {
        HStack(alignment: .center, spacing: 2.5) {
            ForEach(Array(levels.enumerated()), id: \.offset) { _, l in
                Capsule()
                    .fill(LinearGradient(colors: [Palette.aurora[0], Palette.aurora[2]],
                                         startPoint: .bottom, endPoint: .top))
                    .frame(width: 3, height: 4 + l * 20)
            }
        }
        .frame(height: 24)
        .animation(.easeOut(duration: 0.08), value: levels)
    }
}

/// Texte « en train de réfléchir » avec un reflet qui défile.
struct ShimmerText: View {
    var text: String

    var body: some View {
        TimelineView(.animation) { ctx in
            let t = ctx.date.timeIntervalSinceReferenceDate
            let phase = CGFloat((t * 0.7).truncatingRemainder(dividingBy: 1))
            Text(text)
                .font(.system(size: 13.5, weight: .medium))
                .foregroundStyle(.secondary)
                .overlay(
                    LinearGradient(colors: [.clear, .white.opacity(0.9), .clear],
                                   startPoint: UnitPoint(x: phase * 2 - 0.6, y: 0.5),
                                   endPoint: UnitPoint(x: phase * 2 - 0.1, y: 0.5))
                        .mask(Text(text).font(.system(size: 13.5, weight: .medium)))
                )
        }
    }
}

/// Mode discret : verre le plus transparent possible (il prend la couleur de ce qu'il y a dessous).
private struct DiscreetGlassKey: EnvironmentKey { static let defaultValue = false }

extension EnvironmentValues {
    var discreetGlass: Bool {
        get { self[DiscreetGlassKey.self] }
        set { self[DiscreetGlassKey.self] = newValue }
    }
}

/// Verre : Liquid Glass sur macOS 26 (avec morphing entre formes), matériau translucide avant.
/// En mode discret : verre « clair » (sans dépoli opaque), sans ombre ni liseré marqué.
struct GlassModifier<S: Shape>: ViewModifier {
    var shape: S
    var id: String?
    var ns: Namespace.ID?
    var shadow: Bool
    @Environment(\.discreetGlass) private var discreet

    func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            let glassed = content.glassEffect(discreet ? .clear : .regular, in: shape)
            Group {
                if let id, let ns { glassed.glassEffectID(id, in: ns) } else { glassed }
            }
            .shadow(color: .black.opacity(shadow && !discreet ? 0.16 : 0), radius: 16, y: 6)
        } else if discreet {
            content
                .background(.ultraThinMaterial.opacity(0.55), in: shape)
                .overlay(shape.stroke(.white.opacity(0.12), lineWidth: 0.6))
        } else {
            content
                .background(.ultraThinMaterial, in: shape)
                .overlay(shape.stroke(.white.opacity(0.2), lineWidth: 0.8))
                .shadow(color: .black.opacity(shadow ? 0.22 : 0), radius: 16, y: 6)
        }
    }
}

/// Conteneur qui permet aux éléments en verre de fusionner / se transformer les uns en les autres.
struct GlassGroup<Content: View>: View {
    var spacing: CGFloat = 16
    @ViewBuilder var content: Content

    var body: some View {
        if #available(macOS 26.0, *) {
            GlassEffectContainer(spacing: spacing) { content }
        } else {
            content
        }
    }
}

extension View {
    func glass<S: Shape>(_ shape: S, id: String? = nil, in ns: Namespace.ID? = nil, shadow: Bool = true) -> some View {
        modifier(GlassModifier(shape: shape, id: id, ns: ns, shadow: shadow))
    }

    func glass(radius: CGFloat = 20, id: String? = nil, in ns: Namespace.ID? = nil) -> some View {
        glass(RoundedRectangle(cornerRadius: radius, style: .continuous), id: id, in: ns)
    }
}

struct IconButton: View {
    var symbol: String
    var help: String
    var action: () -> Void
    @State private var hover = false

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 11, weight: .semibold))
                .frame(width: 24, height: 24)
                .background(Circle().fill(.primary.opacity(hover ? 0.12 : 0.0)))
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .foregroundStyle(.secondary)
        .help(help)
        .onHover { hover = $0 }
    }
}

/// Rendu Markdown léger (gras, italique, `code`, liens) ligne par ligne, avec puces.
struct MarkdownText: View {
    var text: String
    var size: CGFloat = 13.5

    var body: some View {
        VStack(alignment: .leading, spacing: 5) {
            ForEach(Array(paragraphs.enumerated()), id: \.offset) { _, line in
                if let item = bullet(line) {
                    HStack(alignment: .firstTextBaseline, spacing: 7) {
                        Circle().fill(Palette.accent).frame(width: 5, height: 5).offset(y: -2)
                        inline(item)
                    }
                } else {
                    inline(line)
                }
            }
        }
    }

    private var paragraphs: [String] {
        text.components(separatedBy: "\n")
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
    }

    private func bullet(_ line: String) -> String? {
        for p in ["- ", "• ", "* "] where line.hasPrefix(p) { return String(line.dropFirst(p.count)) }
        if let r = line.range(of: #"^\d+[\.\)] "#, options: .regularExpression) {
            return String(line[r.upperBound...])
        }
        return nil
    }

    private func inline(_ s: String) -> some View {
        let clean = s.replacingOccurrences(of: #"^#+\s*"#, with: "", options: .regularExpression)
        let attr = (try? AttributedString(markdown: clean,
            options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace))) ?? AttributedString(clean)
        return Text(attr)
            .font(.system(size: size))
            .lineSpacing(2.5)
            .fixedSize(horizontal: false, vertical: true)
            .textSelection(.enabled)
    }
}
