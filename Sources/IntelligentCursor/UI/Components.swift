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
/// Dégradé appliqué directement au texte (pas de masque : le verre dessous n'est pas recalculé hors écran).
struct ShimmerText: View {
    var text: String

    var body: some View {
        TimelineView(.animation(minimumInterval: 1 / 30)) { ctx in
            let t = ctx.date.timeIntervalSinceReferenceDate
            let p = (t * 0.7).truncatingRemainder(dividingBy: 1) * 1.6 - 0.3   // -0.3 … 1.3
            let base = Color.primary.opacity(0.5), light = Color.primary.opacity(0.95)
            Text(text)
                .font(.system(size: 13.5, weight: .medium))
                .foregroundStyle(LinearGradient(stops: [
                    .init(color: base, location: 0),
                    .init(color: base, location: min(max(p - 0.18, 0), 1)),
                    .init(color: light, location: min(max(p, 0), 1)),
                    .init(color: base, location: min(max(p + 0.18, 0), 1)),
                    .init(color: base, location: 1),
                ], startPoint: .leading, endPoint: .trailing))
        }
    }
}

/// Petit indicateur d'activité dessiné en SwiftUI (le ProgressView d'AppKit abîme le verre qui l'entoure).
struct Spinner: View {
    var size: CGFloat = 14

    var body: some View {
        TimelineView(.animation(minimumInterval: 1 / 30)) { ctx in
            let angle = (ctx.date.timeIntervalSinceReferenceDate * 360).truncatingRemainder(dividingBy: 360)
            Circle()
                .trim(from: 0, to: 0.72)
                .stroke(Color.secondary, style: StrokeStyle(lineWidth: 1.8, lineCap: .round))
                .rotationEffect(.degrees(angle))
                .frame(width: size, height: size)
        }
    }
}

/// Mode discret : niveau de visibilité (nil hors mode discret).
private struct DiscreetLevelKey: EnvironmentKey { static let defaultValue: DiscreetVisibility? = nil }

extension EnvironmentValues {
    var discreetLevel: DiscreetVisibility? {
        get { self[DiscreetLevelKey.self] }
        set { self[DiscreetLevelKey.self] = newValue }
    }
}

/// Verre : Liquid Glass sur macOS 26 (avec morphing entre formes), matériau translucide avant.
/// En mode discret, selon la visibilité choisie : verre dépoli sans ombre, verre clair, simple voile, ou rien
/// (le texte garde alors un halo pour rester lisible).
struct GlassModifier<S: Shape>: ViewModifier {
    var shape: S
    var id: String?
    var ns: Namespace.ID?
    var shadow: Bool
    @Environment(\.discreetLevel) private var level
    @Environment(\.colorScheme) private var scheme

    func body(content: Content) -> some View {
        switch level {
        case .invisible?:
            halo(content).contentShape(shape)
        case .semiInvisible?:
            halo(content)
                .background(shape.fill(.ultraThinMaterial.opacity(0.22)))
                .overlay(shape.stroke(Color.primary.opacity(0.06), lineWidth: 0.5))
                .contentShape(shape)
        case .semiVisible?:
            glass(content, clear: true, shadowOpacity: 0)
        case .visible?:
            glass(content, clear: false, shadowOpacity: 0)
        case nil:
            glass(content, clear: false, shadowOpacity: shadow ? 0.16 : 0)
        }
    }

    @ViewBuilder
    private func glass(_ content: Content, clear: Bool, shadowOpacity: Double) -> some View {
        if #available(macOS 26.0, *) {
            let glassed = content.glassEffect(clear ? .clear : .regular, in: shape)
            Group {
                if let id, let ns { glassed.glassEffectID(id, in: ns) } else { glassed }
            }
            .shadow(color: .black.opacity(shadowOpacity), radius: 16, y: 6)
        } else {
            content
                .background(clear ? AnyShapeStyle(.ultraThinMaterial.opacity(0.55)) : AnyShapeStyle(.ultraThinMaterial), in: shape)
                .overlay(shape.stroke(.white.opacity(clear ? 0.12 : 0.2), lineWidth: clear ? 0.6 : 0.8))
                .shadow(color: .black.opacity(shadowOpacity * 1.4), radius: 16, y: 6)
        }
    }

    /// Halo de la couleur opposée au texte : lisible sur n'importe quel fond, sans panneau.
    private func halo(_ content: Content) -> some View {
        let c: Color = scheme == .dark ? .black : .white
        return content
            .shadow(color: c.opacity(0.6), radius: 1)
            .shadow(color: c.opacity(0.25), radius: 2.5)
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
        .tip(help)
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

/// Info-bulle de la bulle, coupée en mode discret : une info-bulle système qui surgit après un moment
/// (« ↩ pour envoyer… /bg… ») trahirait l'app aux yeux des autres.
private struct TipModifier: ViewModifier {
    var text: String
    @Environment(\.discreetLevel) private var discreet

    func body(content: Content) -> some View {
        if discreet == nil { content.help(text) } else { content }
    }
}

extension View {
    func tip(_ text: String) -> some View { modifier(TipModifier(text: text)) }
}
