import SwiftUI
import Combine

// MARK: - Pages

private enum SettingsGroup: String, CaseIterable {
    case use = "Utilisation"
    case brain = "Intelligence"
    case system = "Système"
}

private enum SettingsPage: String, CaseIterable, Identifiable {
    case general, discretion, silent, commands, intelligence, agent, limits, permissions, updates, journal
    var id: String { rawValue }

    var title: String {
        switch self {
        case .general: return "Général"
        case .discretion: return "Discrétion"
        case .silent: return "Question silencieuse"
        case .commands: return "Raccourcis"
        case .intelligence: return "Modèle et réponses"
        case .agent: return "Mode Agent"
        case .limits: return "Limite d'appels"
        case .permissions: return "Autorisations"
        case .updates: return "Mises à jour"
        case .journal: return "Journal"
        }
    }

    var subtitle: String {
        switch self {
        case .general: return "Ce qui se passe quand tu appelles l'app, et comment elle te répond."
        case .discretion: return "Rendre la bulle presque invisible, et ne rien garder."
        case .silent: return "Un raccourci, ton écran, une réponse, sans ouvrir de bulle."
        case .commands: return "Le déclencheur et le raccourci de chaque action."
        case .intelligence: return "Qui répond, avec quel modèle, et dans quel style."
        case .agent: return "Claude utilise ta souris et ton clavier pour faire la tâche."
        case .limits: return "Plafonner le nombre de requêtes envoyées à l'API."
        case .permissions: return "Ce que macOS doit autoriser pour que l'app fonctionne."
        case .updates: return "Recevoir les nouvelles versions automatiquement."
        case .journal: return "Ce que l'app a fait, pour comprendre un problème et l'envoyer."
        }
    }

    var symbol: String {
        switch self {
        case .general: return "gearshape"
        case .discretion: return "eye.slash"
        case .silent: return "circle.dotted"
        case .commands: return "command"
        case .intelligence: return "sparkles"
        case .agent: return "cursorarrow.click.2"
        case .limits: return "gauge.with.dots.needle.33percent"
        case .permissions: return "lock.shield"
        case .updates: return "arrow.down.circle"
        case .journal: return "doc.text.magnifyingglass"
        }
    }

    var tint: Color {
        switch self {
        case .general: return .gray
        case .discretion: return .indigo
        case .silent: return .teal
        case .commands: return .blue
        case .intelligence: return .purple
        case .agent: return .orange
        case .limits: return .pink
        case .permissions: return .green
        case .updates: return .cyan
        case .journal: return .brown
        }
    }

    var group: SettingsGroup {
        switch self {
        case .general, .discretion, .silent, .commands: return .use
        case .intelligence, .agent, .limits: return .brain
        case .permissions, .updates, .journal: return .system
        }
    }

    /// Mots-clés pour la recherche (en plus du titre et du sous-titre).
    var keywords: String {
        switch self {
        case .general: return "sélection surligné finder fichiers joindre bulle traversante souris web recherche météo pointeur vidéo voix lire haute langue mémoire conversations historique jours"
        case .discretion: return "discret invisible semi visible verre transparent privé historique capture"
        case .silent: return "silencieuse point survol surbrillance écrire écran annoter copier frappe taper clic agent automatique question préenregistrée indicateur voile soulignement manuscrite encre"
        case .commands: return "commandes raccourcis clavier touche déclencheur cmd ⌘ copier coller"
        case .intelligence: return "fournisseur clé api anthropic claude openai mistral ollama local modèle opus sonnet haiku réflexion effort humanize style instructions personnalisées"
        case .agent: return "agent souris clavier automatique demander confirmer rapide opus"
        case .limits: return "limite rate limit appels quota coût minute heure écart préréglage"
        case .permissions: return "autorisations accessibilité enregistrement écran micro reconnaissance vocale"
        case .updates: return "mise à jour version github dépôt release"
        case .journal: return "journal log logs erreurs exporter diagnostic bug problème plantage détaillé"
        }
    }

    func matches(_ query: String) -> Bool {
        let q = Self.fold(query).trimmingCharacters(in: .whitespaces)
        if q.isEmpty { return true }
        let hay = Self.fold("\(title) \(subtitle) \(keywords)")
        return q.split(separator: " ").allSatisfy { hay.contains($0) }
    }

    static func fold(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: Locale(identifier: "fr_FR"))
    }
}

// MARK: - Fenêtre

struct SettingsView: View {
    /// Dernière page ouverte, sauf s'il manque une autorisation ou une clé.
    @State private var page: SettingsPage =
        (!HotkeyMonitor.isTrusted || !ScreenCapturer.hasPermission) ? .permissions
        : (!Provider.hasCredentials ? .intelligence
           : SettingsPage(rawValue: UserDefaults.standard.string(forKey: "settingsPage") ?? "") ?? .general)
    @State private var query = ""
    @State private var tick = 0
    @AppStorage(PrefKey.discreet) private var discreet = false
    @AppStorage(PrefKey.silentEnabled) private var silentEnabled = false
    @AppStorage(PrefKey.rateLimitEnabled) private var rateLimit = false
    @AppStorage(PrefKey.verboseLog) private var verboseLog = false
    @AppStorage(Provider.prefKey) private var providerID = Provider.anthropic.rawValue
    private let timer = Timer.publish(every: 2, on: .main, in: .common).autoconnect()

    private var results: [SettingsPage] { SettingsPage.allCases.filter { $0.matches(query) } }

    var body: some View {
        HStack(spacing: 0) {
            sidebar
                .frame(width: 262)
                .background(Color.primary.opacity(0.035))
            Divider().opacity(0.6)
            detail
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        }
        .frame(width: 880, height: 660)
        .onReceive(timer) { _ in tick += 1 }
        .onChange(of: page) { _, p in UserDefaults.standard.set(p.rawValue, forKey: "settingsPage") }
    }

    // MARK: Barre latérale

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 10) {
                Orb(size: 26, speed: 0.12)
                VStack(alignment: .leading, spacing: 0) {
                    Text("Intelligent Cursor").font(.system(size: 13, weight: .semibold))
                    Text("Version \(Updater.shared.currentVersion)")
                        .font(.system(size: 10.5))
                        .foregroundStyle(.secondary)
                }
            }
            .padding(.horizontal, 16)
            .padding(.top, 40)
            .padding(.bottom, 12)

            HStack(spacing: 6) {
                Image(systemName: "magnifyingglass").foregroundStyle(.secondary).font(.system(size: 11.5))
                TextField("Rechercher un réglage", text: $query)
                    .textFieldStyle(.plain)
                    .font(.system(size: 12.5))
                    .onSubmit { if let first = results.first { page = first } }
                if !query.isEmpty {
                    Button { query = "" } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary) }
                        .buttonStyle(.plain)
                }
            }
            .padding(.horizontal, 9)
            .padding(.vertical, 6)
            .background(RoundedRectangle(cornerRadius: 7, style: .continuous).fill(Color.primary.opacity(0.06)))
            .padding(.horizontal, 12)
            .padding(.bottom, 10)

            ScrollView {
                VStack(alignment: .leading, spacing: 2) {
                    ForEach(SettingsGroup.allCases, id: \.self) { group in
                        let pages = results.filter { $0.group == group }
                        if !pages.isEmpty {
                            Text(group.rawValue.uppercased())
                                .font(.system(size: 10, weight: .semibold))
                                .foregroundStyle(.tertiary)
                                .padding(.horizontal, 10)
                                .padding(.top, 10)
                                .padding(.bottom, 3)
                            ForEach(pages) { p in sidebarRow(p) }
                        }
                    }
                    if results.isEmpty {
                        Text("Aucun réglage ne correspond.")
                            .font(.system(size: 12))
                            .foregroundStyle(.secondary)
                            .padding(10)
                    }
                }
                .padding(.horizontal, 8)
                .padding(.bottom, 12)
            }
        }
    }

    private func sidebarRow(_ p: SettingsPage) -> some View {
        Button { page = p } label: {
            HStack(spacing: 9) {
                Image(systemName: p.symbol)
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.white)
                    .frame(width: 22, height: 22)
                    .background(RoundedRectangle(cornerRadius: 6, style: .continuous).fill(p.tint.gradient))
                Text(p.title)
                    .font(.system(size: 12.5, weight: page == p ? .semibold : .regular))
                    .lineLimit(1)
                Spacer(minLength: 4)
                badge(p)
            }
            .padding(.horizontal, 6)
            .padding(.vertical, 4)
            .background(RoundedRectangle(cornerRadius: 7, style: .continuous)
                .fill(page == p ? Color.primary.opacity(0.09) : .clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    /// Repère à droite d'une page : « Activé », ou un point orange s'il manque quelque chose.
    @ViewBuilder private func badge(_ p: SettingsPage) -> some View {
        let _ = tick
        switch p {
        case .discretion where discreet, .silent where silentEnabled, .limits where rateLimit, .journal where verboseLog:
            Text(p == .journal ? "Détaillé" : "Activé")
                .font(.system(size: 9.5, weight: .semibold))
                .foregroundStyle(Palette.accent)
                .padding(.horizontal, 5)
                .padding(.vertical, 1.5)
                .background(Capsule().fill(Palette.accent.opacity(0.13)))
        case .permissions where !HotkeyMonitor.isTrusted || !ScreenCapturer.hasPermission,
             .intelligence where !(Provider(rawValue: providerID) ?? .anthropic).isReady:
            Circle().fill(Color.orange).frame(width: 7, height: 7)
                .help("À configurer")
        default:
            EmptyView()
        }
    }

    // MARK: Contenu

    private var detail: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 12) {
                Image(systemName: page.symbol)
                    .font(.system(size: 17, weight: .semibold))
                    .foregroundStyle(.white)
                    .frame(width: 36, height: 36)
                    .background(RoundedRectangle(cornerRadius: 9, style: .continuous).fill(page.tint.gradient))
                VStack(alignment: .leading, spacing: 2) {
                    Text(page.title).font(.system(size: 19, weight: .semibold))
                    Text(page.subtitle).font(.system(size: 12)).foregroundStyle(.secondary)
                }
                Spacer()
            }
            .padding(.horizontal, 28)
            .padding(.top, 36)
            .padding(.bottom, 4)

            Group {
                switch page {
                case .general: GeneralSettings()
                case .discretion: DiscretionSettings()
                case .silent: SilentSettings()
                case .commands: CommandsSettings()
                case .intelligence: IntelligenceSettings()
                case .agent: AgentSettings()
                case .limits: LimitSettings()
                case .permissions: PermissionSettings()
                case .updates: UpdateSettings()
                case .journal: JournalSettings()
                }
            }
            .id(page)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        }
    }
}

/// Pied de section en petit texte gris.
private func footnote(_ s: LocalizedStringKey) -> some View {
    Text(s).font(.system(size: 11)).foregroundStyle(.secondary)
}

// MARK: - Général

private struct GeneralSettings: View {
    @AppStorage(PrefKey.language) private var language = "fr-FR"
    @AppStorage(PrefKey.speakAnswers) private var speak = false
    @AppStorage(PrefKey.videoMode) private var video = true
    @AppStorage(PrefKey.pointing) private var pointing = true
    @AppStorage(PrefKey.webSearch) private var webSearch = true
    @AppStorage(PrefKey.autoSendSelection) private var autoSendSelection = true
    @AppStorage(PrefKey.attachFinderSelection) private var attachFinderSelection = true
    @AppStorage(PrefKey.clickThrough) private var clickThrough = true
    @AppStorage(PrefKey.historyContextDays) private var historyDays = 5

    var body: some View {
        Form {
            Section {
                HStack(spacing: 10) {
                    Image(systemName: "keyboard").foregroundStyle(.secondary).frame(width: 24)
                    VStack(alignment: .leading, spacing: 3) {
                        Text("Déclencheur : \(Prefs.shortcut.keycaps().joined(separator: " "))").font(.system(size: 12.5, weight: .medium))
                        Text(Prefs.shortcut.usageHint + "   ·   Échap : fermer")
                            .font(.system(size: 11.5)).foregroundStyle(.secondary)
                    }
                }
                .padding(.vertical, 2)
            } header: {
                Text("En bref")
            } footer: {
                footnote("Le déclencheur et tous les raccourcis se changent dans Raccourcis.")
            }

            Section("Quand tu appelles l'app") {
                ModeToggle(isOn: $autoSendSelection, symbol: "text.cursor", title: "Envoyer tout de suite le texte surligné",
                           detail: "Si du texte est surligné quand tu appelles l'app (double appui, ou maintien sans parler), il part directement à Claude, sans rien écrire.")
                ModeToggle(isOn: $attachFinderSelection, symbol: "paperclip", title: "Joindre la sélection du Finder",
                           detail: "Les fichiers ou le dossier sélectionnés dans le Finder sont joints à ta question (macOS demande une fois l'autorisation). Tu peux aussi glisser des fichiers sur la bulle.")
                ModeToggle(isOn: $clickThrough, symbol: "cursorarrow.motionlines", title: "Bulle traversante",
                           detail: "La souris passe à travers la bulle : la page dessous ne voit jamais le curseur la quitter. Maintiens ⌥ pour cliquer sur la bulle.")
                ModeToggle(isOn: $video, symbol: "video", title: "Mode vidéo",
                           detail: "Plusieurs captures pendant que tu parles, pour suivre ce qui bouge à l'écran.")
            }

            Section("Réponses") {
                ModeToggle(isOn: $webSearch, symbol: "globe", title: "Recherche web et API gratuites",
                           detail: "Actualité, météo, cours, Wikipédia… Claude ne cherche que si l'écran ne suffit pas (~0,01 $ par recherche web).")
                ModeToggle(isOn: $pointing, symbol: "hand.point.up.left", title: "Pointeur animé",
                           detail: "Claude montre les éléments dont il parle directement à l'écran.")
                ModeToggle(isOn: $speak, symbol: "speaker.wave.2", title: "Lire les réponses à voix haute",
                           detail: "Jamais en mode discret.")
                Picker("Langue de la voix et de la dictée", selection: $language) {
                    Text("Français").tag("fr-FR")
                    Text("English (US)").tag("en-US")
                    Text("English (UK)").tag("en-GB")
                    Text("Español").tag("es-ES")
                    Text("Deutsch").tag("de-DE")
                    Text("Italiano").tag("it-IT")
                }
            }

            Section {
                Stepper(value: $historyDays, in: 0...30) {
                    HStack {
                        Text("Conversations passées accessibles")
                        Spacer()
                        Text(historyDays == 0 ? "Désactivé" : "\(historyDays) jour\(historyDays > 1 ? "s" : "")")
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                    }
                }
            } header: {
                Text("Mémoire des conversations")
            } footer: {
                footnote("Claude (et l'agent) peut relire tes conversations de cette période quand tu y fais référence (« avec ce que tu as fait dans la discussion précédente… »), et tu peux en reprendre une depuis l'Historique. Tout reste sur ce Mac ; rien en mode privé.")
            }
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
    }
}

// MARK: - Discrétion

private struct DiscretionSettings: View {
    @AppStorage(PrefKey.discreet) private var discreet = false
    @AppStorage(PrefKey.privateMode) private var privateMode = false
    @AppStorage(PrefKey.discreetVisibility) private var discreetVisibility = DiscreetVisibility.semiVisible.rawValue

    var body: some View {
        Form {
            Section {
                ModeToggle(isOn: $discreet, symbol: "eye.circle", title: "Mode discret",
                           detail: "Bulle réduite en verre transparent qui prend la couleur de ce qu'il y a dessous, sans animation, sans voix ni info-bulle. La réponse s'efface seule après 10 s.")
                VStack(alignment: .leading, spacing: 6) {
                    Picker("Visibilité", selection: $discreetVisibility) {
                        ForEach(DiscreetVisibility.allCases) { Text($0.label).tag($0.rawValue) }
                    }
                    .pickerStyle(.segmented)
                    Text((DiscreetVisibility(rawValue: discreetVisibility) ?? .semiVisible).detail)
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                }
                .padding(.leading, 36)
                .disabled(!discreet)
                .opacity(discreet ? 1 : 0.45)
            } header: {
                Text("Bulle")
            } footer: {
                footnote("La bulle, le pointeur et le point de la question silencieuse n'apparaissent jamais dans les captures ni les partages d'écran.")
            }

            Section("Traces") {
                ModeToggle(isOn: $privateMode, symbol: "eye.slash", title: "Mode privé",
                           detail: "Rien n'est enregistré : ni historique, ni mémoire de conversation.")
            }
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
    }
}

// MARK: - Question silencieuse

private struct SilentSettings: View {
    @AppStorage(PrefKey.silentEnabled) private var silentEnabled = false
    @AppStorage(PrefKey.silentQuestion) private var silentQuestion = ""
    @AppStorage(PrefKey.silentDelivery) private var silentDelivery = SilentDelivery.hover.rawValue
    @AppStorage(PrefKey.silentTypingSpeed) private var silentSpeed = TypingSpeed.normal.rawValue
    @AppStorage(PrefKey.silentHighlightStyle) private var highlightStyle = HighlightStyle.veil.rawValue
    @AppStorage(PrefKey.silentNoteFont) private var noteFont = 0
    @AppStorage(PrefKey.silentNoteStrength) private var noteStrength = 1

    private var delivery: SilentDelivery { SilentDelivery(rawValue: silentDelivery) ?? .hover }

    var body: some View {
        Form {
            Section {
                ModeToggle(isOn: $silentEnabled, symbol: "circle.dotted", title: "Activer la question silencieuse",
                           detail: "Désactivée par défaut. Seul un point de quelques pixels apparaît près du curseur.")
                HStack {
                    Text("Raccourci")
                    Spacer()
                    Text(Command.silentAsk.shortcutLabel ?? "Aucun")
                        .font(.system(size: 12.5, weight: .medium, design: .rounded))
                        .foregroundStyle(.secondary)
                }
            } footer: {
                footnote("Le raccourci se change dans Raccourcis. Échap annule tout.")
            }

            Group {
                Section {
                    TextField("Question", text: $silentQuestion, prompt: Text(Prefs.silentDefaultQuestion), axis: .vertical)
                        .lineLimit(1...4)
                        .textFieldStyle(.roundedBorder)
                } header: {
                    Text("1. La question envoyée avec ton écran")
                } footer: {
                    footnote("Laisse vide pour la question par défaut.")
                }

                Section {
                    ForEach(SilentDelivery.allCases) { d in
                        DeliveryRow(delivery: d, selected: delivery == d) { silentDelivery = d.rawValue }
                    }
                } header: {
                    Text("2. Comment tu reçois la réponse")
                }

                if let options = deliveryOptions {
                    Section {
                        options
                    } header: {
                        Text("3. Réglages de « \(delivery.label) »")
                    }
                }

                Section {
                    LegendRow(symbol: "circle.dotted", text: "Le point pulse : Claude réfléchit.")
                    LegendRow(symbol: "circle.fill", text: "Point plein : la réponse est prête (survole-le, ou regarde l'écran).")
                    LegendRow(symbol: "circle", text: "Cercle vide : clique dans un champ pour que la réponse s'y écrive.")
                    LegendRow(symbol: "checkmark", text: "Coche : c'est écrit ou fait, le point s'efface.")
                    LegendRow(symbol: "xmark", text: "Petite croix : échec (détails dans Journal).")
                } header: {
                    Text("Lire le point")
                }
            }
            .disabled(!silentEnabled)
            .opacity(silentEnabled ? 1 : 0.45)
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
    }

    private var deliveryOptions: AnyView? {
        switch delivery {
        case .highlight:
            return AnyView(VStack(alignment: .leading, spacing: 6) {
                Picker("Indicateur", selection: $highlightStyle) {
                    ForEach(HighlightStyle.allCases) { Text($0.label).tag($0.rawValue) }
                }
                .pickerStyle(.segmented)
                Text((HighlightStyle(rawValue: highlightStyle) ?? .veil).detail + " Plus pâle encore en mode discret.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            })
        case .annotate:
            return AnyView(VStack(alignment: .leading, spacing: 8) {
                Picker("Écriture", selection: $noteFont) {
                    Text("Manuscrite").tag(0)
                    Text("Normale").tag(1)
                }
                .pickerStyle(.segmented)
                Picker("Intensité", selection: $noteStrength) {
                    Text("Pâle").tag(0)
                    Text("Normale").tag(1)
                    Text("Forte").tag(2)
                }
                .pickerStyle(.segmented)
                Text("L'encre s'adapte au fond (bleu foncé sur fond clair, bleu pâle sur fond sombre). Un cran plus pâle en mode discret. Pour bien placer les réponses, préfère Sonnet ou Opus.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            })
        case .typeOnClick:
            return AnyView(Picker("Vitesse de frappe", selection: $silentSpeed) {
                ForEach(TypingSpeed.allCases) { Text($0.label).tag($0.rawValue) }
            }
            .pickerStyle(.segmented))
        default:
            return nil
        }
    }
}

/// Une façon de recevoir la réponse : bouton radio + titre + explication.
private struct DeliveryRow: View {
    var delivery: SilentDelivery
    var selected: Bool
    var action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(alignment: .top, spacing: 10) {
                Image(systemName: selected ? "largecircle.fill.circle" : "circle")
                    .font(.system(size: 14))
                    .foregroundStyle(selected ? Palette.accent : .secondary)
                    .padding(.top, 1)
                VStack(alignment: .leading, spacing: 2) {
                    Text(delivery.label).font(.system(size: 13, weight: selected ? .semibold : .regular))
                    Text(delivery.detail)
                        .font(.system(size: 11))
                        .foregroundStyle(delivery == .agent ? Color.orange : .secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 0)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

private struct LegendRow: View {
    var symbol: String
    var text: String
    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: symbol).font(.system(size: 9, weight: .bold)).foregroundStyle(Palette.accent).frame(width: 24)
            Text(text).font(.system(size: 12))
        }
    }
}

// MARK: - Mode Agent

private struct AgentSettings: View {
    @AppStorage(PrefKey.agentConfirm) private var agentConfirm = true
    @AppStorage(PrefKey.agentModel) private var agentModel = ModelChoice.opus.rawValue
    @AppStorage(PrefKey.agentFast) private var agentFast = true

    var body: some View {
        Form {
            Section {
                Picker("Modèle de l'agent", selection: $agentModel) {
                    ForEach(ModelChoice.allCases) { Text($0.label).tag($0.rawValue) }
                }
                if agentModel == ModelChoice.opus.rawValue {
                    Toggle(isOn: $agentFast) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Mode rapide")
                            Text("Opus 5.5 répond jusqu'à 2,5× plus vite. Coût de l'agent doublé (8 $ / 40 $ par million de tokens).")
                                .font(.system(size: 11)).foregroundStyle(.secondary)
                        }
                    }
                }
            } header: {
                Text("Modèle")
            }

            Section {
                Picker("Actions de l'agent", selection: $agentConfirm) {
                    Text("Demander").tag(true)
                    Text("Automatique").tag(false)
                }
                .pickerStyle(.segmented)
                Text(agentConfirm
                     ? "Tu valides chaque clic ou frappe (↩ pour autoriser)."
                     : "L'agent agit librement, sans rien demander. Il s'arrête quand même avant un paiement, un envoi de message, une suppression ou un mot de passe. Échap l'arrête à tout moment.")
                    .font(.system(size: 11.5))
                    .foregroundStyle(agentConfirm ? Color.secondary : Color.orange)
                    .fixedSize(horizontal: false, vertical: true)
            } header: {
                Text("Contrôle")
            } footer: {
                footnote("Active-le avec le bouton \(Image(systemName: "cursorarrow.click.2")) de la barre. Échap l'arrête à tout moment.")
            }
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
    }
}

// MARK: - Mises à jour

private struct UpdateSettings: View {
    @AppStorage(PrefKey.updateRepo) private var updateRepo = ""
    @AppStorage(PrefKey.autoUpdate) private var autoUpdate = true
    @ObservedObject private var updater = Updater.shared

    var body: some View {
        Form {
            Section {
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Version \(updater.currentVersion)").font(.system(size: 13, weight: .medium))
                        if !updater.status.isEmpty {
                            Text(updater.status)
                                .font(.system(size: 11.5))
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    Spacer()
                    Button("Rechercher maintenant") { Task { await updater.check(userInitiated: true) } }
                        .disabled(updater.busy)
                }
                Toggle("Rechercher automatiquement (toutes les 6 h)", isOn: $autoUpdate)
            }

            Section {
                TextField("Dépôt GitHub", text: $updateRepo, prompt: Text("propriétaire/intelligent-cursor"))
            } header: {
                Text("Source")
            } footer: {
                footnote("Les nouvelles versions sont publiées dans les Releases de ce dépôt. Une mise à jour n'est installée que si elle est signée par le même certificat que cette app.")
            }
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
    }
}

// MARK: - Journal

private struct JournalSettings: View {
    @AppStorage(PrefKey.verboseLog) private var verbose = false
    @State private var text = ""
    @State private var errorsOnly = false
    @State private var copied = false
    @State private var confirmClear = false

    private var lines: [Substring] {
        let all = text.split(separator: "\n", omittingEmptySubsequences: true)
        let kept = errorsOnly ? all.filter { $0.contains("[ERREUR]") || $0.contains("[PLANTAGE]") } : all
        return Array(kept.suffix(1500))
    }

    private var errorCount: Int { text.components(separatedBy: "[ERREUR]").count - 1 }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                Button { Diagnostics.export() } label: { Label("Exporter…", systemImage: "square.and.arrow.up") }
                    .buttonStyle(.borderedProminent)
                Button {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(Diagnostics.header() + LogFile.shared.read(), forType: .string)
                    copied = true
                    onMain(after: 1.5) { copied = false }
                } label: { Label(copied ? "Copié" : "Copier", systemImage: copied ? "checkmark" : "doc.on.doc") }
                Button { reload() } label: { Label("Actualiser", systemImage: "arrow.clockwise") }
                Spacer()
                Button { NSWorkspace.shared.activateFileViewerSelecting([LogFile.shared.url]) } label: { Image(systemName: "folder") }
                    .help("Afficher le fichier dans le Finder")
                Button(role: .destructive) { confirmClear = true } label: { Image(systemName: "trash") }
                    .help("Effacer le journal")
                    .confirmationDialog("Effacer le journal ?", isPresented: $confirmClear) {
                        Button("Effacer", role: .destructive) { LogFile.shared.clear(); reload() }
                    }
            }

            HStack(spacing: 14) {
                Picker("", selection: $errorsOnly) {
                    Text("Tout").tag(false)
                    Text(errorCount > 0 ? "Erreurs (\(errorCount))" : "Erreurs").tag(true)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .frame(width: 190)
                Spacer()
                Toggle("Journal détaillé", isOn: $verbose)
                    .toggleStyle(.switch)
                    .controlSize(.small)
                    .help("Ajoute chaque requête à l'API et chaque capture d'écran. Désactivé par défaut.")
            }

            ScrollViewReader { proxy in
                ScrollView([.vertical, .horizontal]) {
                    LazyVStack(alignment: .leading, spacing: 1) {
                        ForEach(Array(lines.enumerated()), id: \.offset) { i, line in
                            Text(String(line))
                                .font(.system(size: 10.5, design: .monospaced))
                                .foregroundStyle(color(line))
                                .textSelection(.enabled)
                                .fixedSize()
                                .id(i)
                        }
                        if lines.isEmpty {
                            Text(errorsOnly ? "Aucune erreur." : "Le journal est vide.")
                                .font(.system(size: 12))
                                .foregroundStyle(.secondary)
                        }
                    }
                    .padding(10)
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(0.045)))
                .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(Color.primary.opacity(0.08)))
                .onAppear { proxy.scrollTo(lines.count - 1, anchor: .bottom) }
                .onChange(of: text) { _, _ in proxy.scrollTo(lines.count - 1, anchor: .bottom) }
                .onChange(of: errorsOnly) { _, _ in proxy.scrollTo(lines.count - 1, anchor: .bottom) }
            }

            Text("Si l'app ne marche pas comme prévu, clique sur Exporter… et envoie le fichier. Il contient la version, les autorisations, les réglages principaux et les événements récents ; jamais ta clé API, tes questions, les réponses ni ce que tu tapes. Pour plus de détails, active « Journal détaillé », reproduis le problème, puis exporte.")
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .padding(.horizontal, 28)
        .padding(.top, 16)
        .padding(.bottom, 20)
        .onAppear(perform: reload)
    }

    private func reload() { text = LogFile.shared.read() }

    private func color(_ line: Substring) -> Color {
        if line.contains("[ERREUR]") || line.contains("[PLANTAGE]") { return .red }
        if line.contains("[DÉTAIL]") { return .secondary }
        return .primary
    }
}

// MARK: - Intelligence

private struct IntelligenceSettings: View {
    @AppStorage(PrefKey.model) private var model = ModelChoice.opus.rawValue
    @AppStorage(PrefKey.effort) private var effort = "low"
    @AppStorage(PrefKey.customInstructions) private var custom = ""
    @AppStorage(PrefKey.humanize) private var humanize = false
    @AppStorage(Provider.prefKey) private var providerID = Provider.anthropic.rawValue

    private var provider: Provider { Provider(rawValue: providerID) ?? .anthropic }

    var body: some View {
        Form {
            Section {
                Picker("Répondre avec", selection: $providerID) {
                    ForEach(Provider.allCases) { Text($0.label).tag($0.rawValue) }
                }
            } header: {
                Text("Fournisseur")
            } footer: {
                footnote("Claude a toutes les fonctions. Les autres répondent à tes questions et voient ton écran si le modèle lit les images ; la recherche web et le mode Agent restent avec Claude (clé Anthropic).")
            }

            ProviderKeySection(provider: provider).id("key-\(providerID)")

            if provider == .anthropic {
                Section("Modèle") {
                    Picker("Modèle", selection: $model) {
                        ForEach(ModelChoice.allCases) { Text($0.label).tag($0.rawValue) }
                    }
                    Picker("Réflexion", selection: $effort) {
                        Text("Rapide").tag("low")
                        Text("Équilibrée").tag("medium")
                        Text("Approfondie").tag("high")
                    }
                    .pickerStyle(.segmented)
                }
            } else {
                ProviderModelSection(provider: provider).id("model-\(providerID)")
            }

            Section {
                ModeToggle(isOn: $humanize, symbol: "scribble", title: "Humanize",
                           detail: "2 ou 3 phrases, naturelles et humaines, un peu générales et approximatives, comme écrites rapidement, mais toujours correctes. Pas de liste, pas de jargon, pas de tournures d'IA.")
            } header: {
                Text("Style des réponses")
            } footer: {
                footnote("Aussi accessible avec le bouton \(Image(systemName: "scribble")) de la barre, le menu ✦, et l'action rapide « Humaniser » pour réécrire un texte sélectionné.")
            }

            Section {
                ZStack(alignment: .topLeading) {
                    if custom.isEmpty {
                        Text("Ex. : Réponds uniquement par la réponse, sans explication.")
                            .font(.system(size: 13))
                            .foregroundStyle(.tertiary)
                            .padding(.top, 8)
                            .padding(.leading, 5)
                            .allowsHitTesting(false)
                    }
                    TextEditor(text: $custom)
                        .font(.system(size: 13))
                        .scrollContentBackground(.hidden)
                        .padding(.vertical, 4)
                }
                .frame(height: 84)
                .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(0.04)))
                .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(Color.primary.opacity(0.08)))

                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 6) {
                        ForEach(Self.presets, id: \.0) { preset in
                            Button(preset.0) { custom = preset.1 }
                                .buttonStyle(ChipStyle(selected: custom == preset.1))
                        }
                        if !custom.isEmpty {
                            Button("Effacer") { custom = "" }
                                .buttonStyle(.link)
                                .font(.system(size: 12))
                                .padding(.leading, 4)
                        }
                    }
                }
            } header: {
                Text("Instructions personnalisées")
            } footer: {
                footnote("Appliquées à chaque question, avant le style par défaut.")
            }
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
    }

    static let presets: [(String, String)] = [
        ("Réponse seule", "Réponds uniquement par la réponse, sans introduction ni explication."),
        ("Montre-moi seulement", "N'écris aucun texte : montre-moi seulement l'élément à l'écran avec le pointeur."),
        ("Étapes", "Donne des étapes numérotées, une seule action par étape, et montre chaque élément à l'écran."),
        ("Pédagogue", "Explique simplement, comme à un débutant, en une ou deux phrases."),
    ]
}

// MARK: - Limite d'appels

private struct LimitSettings: View {
    @AppStorage(PrefKey.rateLimitEnabled) private var rateLimit = false
    @AppStorage(PrefKey.rateLimitPerMinute) private var rateCount = 10
    @AppStorage(PrefKey.rateLimitPeriod) private var ratePeriod = 1
    @AppStorage(PrefKey.rateLimitUnit) private var rateUnit = RateUnit.minute.rawValue
    @AppStorage(PrefKey.rateLimitMinGap) private var rateGap = 0

    private static let ratePresets: [(title: String, count: Int, period: Int, unit: RateUnit, gap: Int)] = [
        ("Prudent", 5, 1, .minute, 3), ("Normal", 20, 1, .minute, 0), ("Large", 200, 1, .hour, 0),
    ]

    private var rateSummary: String {
        let unit = RateUnit(rawValue: rateUnit) ?? .minute
        let period = ratePeriod == 1 ? "par \(unit.label(1))" : "toutes les \(ratePeriod) \(unit.label(ratePeriod))"
        var s = "\(rateCount) appel\(rateCount > 1 ? "s" : "") \(period)"
        if rateGap > 0 { s += ", au moins \(rateGap) s entre deux" }
        return s + "."
    }

    var body: some View {
        Form {
            Section {
                ModeToggle(isOn: $rateLimit, symbol: "gauge.with.dots.needle.33percent", title: "Limiter les appels à l'API",
                           detail: rateLimit ? rateSummary : "Désactivée par défaut : aucune limite.")
            } footer: {
                footnote("Au-delà de la limite, la demande suivante attend qu'une place se libère au lieu d'échouer. Compte tout : questions, recherches, chaque étape de l'agent et les tâches en arrière-plan.")
            }

            Section {
                HStack(spacing: 6) {
                    ForEach(Self.ratePresets, id: \.title) { p in
                        let on = rateCount == p.count && ratePeriod == p.period && rateUnit == p.unit.rawValue && rateGap == p.gap
                        Button(p.title) { rateCount = p.count; ratePeriod = p.period; rateUnit = p.unit.rawValue; rateGap = p.gap }
                            .buttonStyle(ChipStyle(selected: on))
                    }
                }
                HStack {
                    Text("Au maximum")
                    Spacer()
                    TextField("", value: $rateCount, format: .number)
                        .frame(width: 60).multilineTextAlignment(.trailing)
                        .onChange(of: rateCount) { _, v in if v < 1 || v > 10_000 { rateCount = min(max(v, 1), 10_000) } }
                    Stepper("", value: $rateCount, in: 1...10_000).labelsHidden()
                    Text(rateCount > 1 ? "appels" : "appel")
                }
                HStack {
                    Text("Par période de")
                    Spacer()
                    TextField("", value: $ratePeriod, format: .number)
                        .frame(width: 50).multilineTextAlignment(.trailing)
                        .onChange(of: ratePeriod) { _, v in if v < 1 || v > 999 { ratePeriod = min(max(v, 1), 999) } }
                    Stepper("", value: $ratePeriod, in: 1...999).labelsHidden()
                    Picker("", selection: $rateUnit) {
                        ForEach(RateUnit.allCases) { Text($0.label(ratePeriod)).tag($0.rawValue) }
                    }
                    .labelsHidden()
                    .frame(width: 110)
                }
                HStack {
                    Text("Écart minimal entre deux appels")
                    Spacer()
                    TextField("", value: $rateGap, format: .number)
                        .frame(width: 50).multilineTextAlignment(.trailing)
                        .onChange(of: rateGap) { _, v in if v < 0 || v > 3600 { rateGap = min(max(v, 0), 3600) } }
                    Stepper("", value: $rateGap, in: 0...3600).labelsHidden()
                    Text("s")
                }
            } header: {
                Text("Réglage")
            }
            .disabled(!rateLimit)
            .opacity(rateLimit ? 1 : 0.45)
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
    }
}

/// Clé du fournisseur choisi (Trousseau).
private struct ProviderKeySection: View {
    let provider: Provider
    @State private var apiKey: String
    @State private var stored: Bool
    @State private var justSaved = false

    init(provider: Provider) {
        self.provider = provider
        _apiKey = State(initialValue: provider.key ?? "")
        _stored = State(initialValue: provider.key != nil)
    }

    var body: some View {
        Section {
            HStack(spacing: 8) {
                SecureField("Clé API", text: $apiKey, prompt: Text(provider == .anthropic ? "sk-ant-…" : "Clé API"))
                    .labelsHidden()
                    .textFieldStyle(.roundedBorder)
                    .onSubmit(save)
                Button {
                    if let s = NSPasteboard.general.string(forType: .string) {
                        apiKey = s.trimmingCharacters(in: .whitespacesAndNewlines)
                    }
                } label: {
                    Image(systemName: "doc.on.clipboard")
                }
                .help("Coller depuis le presse-papiers")
                Button(justSaved ? "Enregistrée" : "Enregistrer", action: save)
                    .buttonStyle(.borderedProminent)
                    .disabled(provider.needsKey && apiKey.trimmingCharacters(in: .whitespaces).isEmpty)
            }
            HStack(spacing: 6) {
                Circle().fill(stored || !provider.needsKey ? Color.green : Color.orange).frame(width: 7, height: 7)
                Text(stored ? "Clé enregistrée dans le Trousseau"
                     : provider.needsKey ? "Colle ta clé puis clique sur Enregistrer" : "Pas de clé nécessaire pour un serveur local")
                    .font(.system(size: 11.5))
                    .foregroundStyle(.secondary)
                Spacer()
                if let url = provider.keyURL {
                    Link(provider == .local ? "Télécharger Ollama" : "Créer une clé", destination: url)
                        .font(.system(size: 11.5))
                }
            }
        } header: {
            Text(provider.needsKey ? "Clé API \(provider.shortName)" : "Clé API (facultative)")
        }
    }

    private func save() {
        let k = apiKey.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !k.isEmpty || !provider.needsKey else { return }
        provider.saveKey(k)
        stored = !k.isEmpty
        justSaved = true
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { justSaved = false }
    }
}

/// Adresse et modèle d'un fournisseur compatible OpenAI.
private struct ProviderModelSection: View {
    let provider: Provider
    @State private var url: String
    @State private var model: String
    @State private var models: [String] = []
    @State private var status: String?
    @State private var loading = false
    @State private var testing = false

    init(provider: Provider) {
        self.provider = provider
        _url = State(initialValue: provider.url)
        _model = State(initialValue: provider.model)
    }

    var body: some View {
        Section {
            TextField("Adresse", text: $url, prompt: Text("https://…/v1"))
                .onChange(of: url) { _, v in UserDefaults.standard.set(v.trimmingCharacters(in: .whitespaces), forKey: provider.urlKey) }
            HStack(spacing: 8) {
                TextField("Modèle", text: $model, prompt: Text(provider.defaultModel.isEmpty ? "nom-du-modèle" : provider.defaultModel))
                    .onChange(of: model) { _, v in UserDefaults.standard.set(v.trimmingCharacters(in: .whitespaces), forKey: provider.modelKey) }
                if !models.isEmpty {
                    Menu {
                        ForEach(models, id: \.self) { m in Button(m) { model = m } }
                    } label: {
                        Image(systemName: "chevron.up.chevron.down")
                    }
                    .menuStyle(.borderlessButton)
                    .fixedSize()
                    .help("Modèles disponibles")
                }
                Button(loading ? "Chargement…" : "Charger la liste", action: load)
                    .disabled(loading)
                Button(testing ? "Test…" : "Tester", action: test)
                    .disabled(testing)
                    .help("Pose une mini-question au modèle pour vérifier qu'il marche et qu'il voit les images")
            }
            if let status {
                Text(status)
                    .font(.system(size: 11.5))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        } header: {
            Text("Modèle")
        } footer: {
            Text(footer)
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
        }
    }

    private var footer: String {
        switch provider {
        case .local: return "Ollama : installe-le puis télécharge un modèle qui lit les images (ex. « ollama pull gemma3 »). LM Studio : adresse http://localhost:1234/v1. Tout reste sur ton Mac."
        case .custom: return "N'importe quel serveur compatible OpenAI (/v1/chat/completions) : vLLM, LocalAI, Azure OpenAI, un proxy d'entreprise…"
        case .deepseek: return "Les modèles DeepSeek ne lisent pas les images : ils répondent sans voir ton écran."
        default: return "Choisis un modèle qui lit les images (vision) pour qu'il voie ton écran ; sinon il répond sans la capture."
        }
    }

    private func test() {
        testing = true
        status = "Test du modèle…"
        Task { @MainActor in
            status = await CompatClient.testModel(provider: provider, model: model)
            testing = false
        }
    }

    private func load() {
        loading = true
        status = "Chargement des modèles…"
        Task { @MainActor in
            defer { loading = false }
            do {
                let list = try await CompatClient.listModels(provider: provider, key: provider.key)
                models = list
                status = list.isEmpty ? "Le fournisseur n'a renvoyé aucun modèle."
                    : "\(list.count) modèles : choisis-en un avec le bouton à côté du champ, de préférence un qui lit les images (vision), puis clique sur Tester."
            } catch {
                status = (error as? ProviderError)?.message ?? "Impossible de charger la liste : \(error.localizedDescription)"
            }
        }
    }
}

// MARK: - Autorisations

private struct PermissionSettings: View {
    @State private var refresh = 0
    private let timer = Timer.publish(every: 1.5, on: .main, in: .common).autoconnect()

    var body: some View {
        Form {
            Section {
                PermissionRow(symbol: "rectangle.dashed.badge.record", title: "Enregistrement de l'écran",
                              detail: "Pour voir ce que tu regardes", ok: ScreenCapturer.hasPermission) {
                    ScreenCapturer.requestPermission()
                    open("Privacy_ScreenCapture")
                }
                PermissionRow(symbol: "accessibility", title: "Accessibilité",
                              detail: "Pour le raccourci clavier global", ok: HotkeyMonitor.isTrusted) {
                    HotkeyMonitor.requestTrust()
                    open("Privacy_Accessibility")
                }
                PermissionRow(symbol: "mic", title: "Micro et reconnaissance vocale",
                              detail: "Pour poser tes questions à voix haute", ok: SpeechRecognizer.hasPermissions) {
                    Task { _ = await SpeechRecognizer.requestPermissions(); refresh += 1 }
                }
            } footer: {
                Text("Après avoir autorisé l'enregistrement de l'écran, quitte et relance l'app.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }
            .id(refresh)
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
        .onReceive(timer) { _ in refresh += 1 }
    }

    private func open(_ pane: String) {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?\(pane)") {
            NSWorkspace.shared.open(url)
        }
    }
}

private struct PermissionRow: View {
    var symbol: String
    var title: String
    var detail: String
    var ok: Bool
    var action: () -> Void

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: symbol)
                .font(.system(size: 15))
                .frame(width: 24)
                .foregroundStyle(.secondary)
            VStack(alignment: .leading, spacing: 1) {
                Text(title)
                Text(detail).font(.system(size: 11)).foregroundStyle(.secondary)
            }
            Spacer()
            if ok {
                Label("Autorisé", systemImage: "checkmark.circle.fill")
                    .labelStyle(.iconOnly)
                    .foregroundStyle(.green)
                    .font(.system(size: 16))
            } else {
                Button("Autoriser", action: action)
            }
        }
        .padding(.vertical, 2)
    }
}

/// Petite pastille cliquable pour les modèles d'instructions.
struct ChipStyle: ButtonStyle {
    var selected: Bool

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 12, weight: .medium))
            .padding(.horizontal, 10)
            .padding(.vertical, 5)
            .background(Capsule().fill(selected ? Palette.accent.opacity(0.18) : Color.primary.opacity(configuration.isPressed ? 0.12 : 0.06)))
            .overlay(Capsule().strokeBorder(selected ? Palette.accent.opacity(0.5) : .clear))
            .foregroundStyle(selected ? Palette.accent : .primary)
    }
}

private struct ModeToggle: View {
    @Binding var isOn: Bool
    var symbol: String
    var title: String
    var detail: String

    var body: some View {
        Toggle(isOn: $isOn) {
            HStack(spacing: 12) {
                Image(systemName: symbol)
                    .font(.system(size: 16))
                    .frame(width: 24)
                    .foregroundStyle(isOn ? Palette.accent : .secondary)
                VStack(alignment: .leading, spacing: 2) {
                    Text(title)
                    Text(detail).font(.system(size: 11)).foregroundStyle(.secondary)
                }
            }
        }
        .toggleStyle(.switch)
    }
}
