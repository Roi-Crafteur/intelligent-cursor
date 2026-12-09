import SwiftUI
import Combine

private enum SettingsTab: String, CaseIterable, Identifiable {
    case general = "Général"
    case commands = "Commandes"
    case intelligence = "Intelligence"
    case permissions = "Autorisations"
    var id: String { rawValue }
    var symbol: String {
        switch self {
        case .general: return "gearshape"
        case .commands: return "command"
        case .intelligence: return "sparkles"
        case .permissions: return "lock.shield"
        }
    }
}

struct SettingsView: View {
    @State private var tab: SettingsTab =
        (!HotkeyMonitor.isTrusted || !ScreenCapturer.hasPermission) ? .permissions
        : (!Provider.hasCredentials ? .intelligence : .general)

    var body: some View {
        VStack(spacing: 0) {
            header
            tabBar
            Divider().opacity(0.5)
            Group {
                switch tab {
                case .general: GeneralSettings()
                case .commands: CommandsSettings()
                case .intelligence: IntelligenceSettings()
                case .permissions: PermissionSettings()
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        }
        .frame(width: 560, height: 620)
    }

    private var header: some View {
        HStack(spacing: 14) {
            Orb(size: 34, speed: 0.12)
            VStack(alignment: .leading, spacing: 2) {
                Text("Intelligent Cursor").font(.system(size: 18, weight: .semibold))
                Text("Ton écran, une question, une réponse.")
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
            }
            Spacer()
        }
        .padding(.horizontal, 26)
        .padding(.top, 34)
        .padding(.bottom, 14)
    }

    private var tabBar: some View {
        HStack(spacing: 4) {
            ForEach(SettingsTab.allCases) { t in
                Button { withAnimation(.easeOut(duration: 0.15)) { tab = t } } label: {
                    Label(t.rawValue, systemImage: t.symbol)
                        .font(.system(size: 12.5, weight: .medium))
                        .padding(.horizontal, 12)
                        .padding(.vertical, 6)
                        .background(Capsule().fill(tab == t ? Color.primary.opacity(0.09) : .clear))
                        .foregroundStyle(tab == t ? Color.primary : Color.secondary)
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
            }
            Spacer()
        }
        .padding(.horizontal, 20)
        .padding(.bottom, 10)
    }
}

// MARK: - Général

private struct GeneralSettings: View {
    @AppStorage(PrefKey.language) private var language = "fr-FR"
    @AppStorage(PrefKey.speakAnswers) private var speak = false
    @AppStorage(PrefKey.videoMode) private var video = true
    @AppStorage(PrefKey.pointing) private var pointing = true
    @AppStorage(PrefKey.discreet) private var discreet = false
    @AppStorage(PrefKey.privateMode) private var privateMode = false
    @AppStorage(PrefKey.agentConfirm) private var agentConfirm = true
    @AppStorage(PrefKey.agentModel) private var agentModel = ModelChoice.opus.rawValue
    @AppStorage(PrefKey.agentFast) private var agentFast = true
    @AppStorage(PrefKey.webSearch) private var webSearch = true
    @AppStorage(PrefKey.autoSendSelection) private var autoSendSelection = true
    @AppStorage(PrefKey.attachFinderSelection) private var attachFinderSelection = true
    @AppStorage(PrefKey.clickThrough) private var clickThrough = true
    @AppStorage(PrefKey.updateRepo) private var updateRepo = ""
    @AppStorage(PrefKey.autoUpdate) private var autoUpdate = true
    @AppStorage(PrefKey.historyContextDays) private var historyDays = 5
    @AppStorage(PrefKey.discreetVisibility) private var discreetVisibility = DiscreetVisibility.semiVisible.rawValue
    @AppStorage(PrefKey.silentEnabled) private var silentEnabled = false
    @AppStorage(PrefKey.silentQuestion) private var silentQuestion = ""
    @AppStorage(PrefKey.silentDelivery) private var silentDelivery = SilentDelivery.hover.rawValue
    @AppStorage(PrefKey.silentTypingSpeed) private var silentSpeed = TypingSpeed.normal.rawValue
    @AppStorage(PrefKey.silentHighlightStyle) private var highlightStyle = HighlightStyle.veil.rawValue
    @AppStorage(PrefKey.silentNoteFont) private var noteFont = 0
    @AppStorage(PrefKey.silentNoteStrength) private var noteStrength = 1
    @ObservedObject private var updater = Updater.shared

    var body: some View {
        Form {
            Section("Modes") {
                ModeToggle(isOn: $discreet, symbol: "eye.circle", title: "Mode discret",
                           detail: "Bulle réduite en verre transparent qui prend la couleur de ce qu'il y a dessous, sans animation ni voix. La réponse s'efface seule après 10 s.")
                if discreet {
                    VStack(alignment: .leading, spacing: 6) {
                        Picker("Visibilité", selection: $discreetVisibility) {
                            ForEach(DiscreetVisibility.allCases) { Text($0.label).tag($0.rawValue) }
                        }
                        .pickerStyle(.segmented)
                        Text((DiscreetVisibility(rawValue: discreetVisibility) ?? .semiVisible).detail)
                            .font(.system(size: 11))
                            .foregroundStyle(.secondary)
                    }
                    .padding(.leading, 30)
                }
                ModeToggle(isOn: $privateMode, symbol: "eye.slash", title: "Mode privé",
                           detail: "Rien n'est enregistré : ni historique, ni mémoire de conversation.")
                ModeToggle(isOn: $autoSendSelection, symbol: "text.cursor", title: "Envoi immédiat du texte surligné",
                           detail: "Si du texte est surligné quand tu appelles l'app (double appui, ou maintien sans parler), il part tout de suite à Claude, sans rien écrire.")
                ModeToggle(isOn: $attachFinderSelection, symbol: "paperclip", title: "Joindre la sélection du Finder",
                           detail: "Si des fichiers ou un dossier sont sélectionnés dans le Finder quand tu appelles l'app, ils sont joints à ta question (macOS demande une fois l'autorisation). Tu peux aussi glisser des fichiers sur la bulle.")
                ModeToggle(isOn: $clickThrough, symbol: "cursorarrow.motionlines", title: "Bulle traversante",
                           detail: "La souris passe à travers la bulle : la page dessous ne voit jamais le curseur la quitter. Maintiens ⌥ pour cliquer sur la bulle.")
                ModeToggle(isOn: $webSearch, symbol: "globe", title: "Recherche web et API gratuites",
                           detail: "Pour l'actualité, la météo, les cours, Wikipédia… Claude ne cherche que si l'écran ne suffit pas (~0,01 $ par recherche web, API publiques gratuites).")
            }

            Section {
                ModeToggle(isOn: $silentEnabled, symbol: "circle.dotted", title: "Question silencieuse",
                           detail: "Un raccourci envoie ton écran avec une question préenregistrée, sans ouvrir de bulle. Seul un point de quelques pixels apparaît près du curseur.")
                if silentEnabled {
                    VStack(alignment: .leading, spacing: 10) {
                        HStack {
                            Text("Raccourci")
                            Spacer()
                            Text(Command.silentAsk.shortcutLabel ?? "Aucun (Réglages › Commandes)")
                                .foregroundStyle(.secondary)
                        }
                        VStack(alignment: .leading, spacing: 4) {
                            Text("Question envoyée")
                            TextField("Question", text: $silentQuestion, prompt: Text(Prefs.silentDefaultQuestion), axis: .vertical)
                                .lineLimit(1...3)
                                .textFieldStyle(.roundedBorder)
                        }
                        VStack(alignment: .leading, spacing: 6) {
                            Picker("La réponse", selection: $silentDelivery) {
                                ForEach(SilentDelivery.allCases) { Text($0.label).tag($0.rawValue) }
                            }
                            .pickerStyle(.segmented)
                            Text((SilentDelivery(rawValue: silentDelivery) ?? .hover).detail)
                                .font(.system(size: 11))
                                .foregroundStyle(silentDelivery == SilentDelivery.agent.rawValue ? Color.orange : .secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                        if silentDelivery == SilentDelivery.highlight.rawValue {
                            VStack(alignment: .leading, spacing: 4) {
                                Picker("Indicateur", selection: $highlightStyle) {
                                    ForEach(HighlightStyle.allCases) { Text($0.label).tag($0.rawValue) }
                                }
                                .pickerStyle(.segmented)
                                Text((HighlightStyle(rawValue: highlightStyle) ?? .veil).detail + " Plus pâle encore en mode discret.")
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                            }
                        }
                        if silentDelivery == SilentDelivery.annotate.rawValue {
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
                        }
                        if silentDelivery == SilentDelivery.typeOnClick.rawValue {
                            Picker("Vitesse de frappe", selection: $silentSpeed) {
                                ForEach(TypingSpeed.allCases) { Text($0.label).tag($0.rawValue) }
                            }
                            .pickerStyle(.segmented)
                        }
                    }
                    .padding(.leading, 30)
                }
            } header: {
                Text("Question silencieuse")
            } footer: {
                Text("Désactivée par défaut. Le point : il pulse pendant la réflexion, devient plein quand la réponse est prête (cercle vide : clique dans un champ pour l'écrire), puis s'efface. Échap annule tout. Il n'apparaît pas dans les captures ni les partages d'écran. Le raccourci se change dans Réglages › Commandes.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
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
                Text("Claude (et l'agent) peut relire tes conversations de cette période quand tu y fais référence (« avec ce que tu as fait dans la discussion précédente, fais… »), et tu peux en reprendre une depuis l'Historique. Tout reste sur ce Mac ; rien en mode privé.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }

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
                Text("Mode Agent")
            } footer: {
                Text("Active-le avec le bouton \(Image(systemName: "cursorarrow.click.2")) de la barre : Claude utilise alors ta souris et ton clavier pour faire la tâche. Échap l'arrête à tout moment.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }

            Section {
                TextField("Dépôt GitHub", text: $updateRepo, prompt: Text("propriétaire/intelligent-cursor"))
                Toggle("Rechercher automatiquement (toutes les 6 h)", isOn: $autoUpdate)
                HStack {
                    Text(updater.status.isEmpty ? "Version \(updater.currentVersion)" : updater.status)
                        .font(.system(size: 11.5))
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer()
                    Button("Rechercher maintenant") { Task { await updater.check(userInitiated: true) } }
                        .disabled(updater.busy)
                }
            } header: {
                Text("Mises à jour")
            } footer: {
                Text("Les nouvelles versions sont publiées dans les Releases du dépôt (scripts/release.sh). Une mise à jour n'est installée que si elle est signée par le même certificat que cette app.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }

            Section("Expérience") {
                Toggle("Mode vidéo : plusieurs captures pendant que tu parles", isOn: $video)
                Toggle("Montrer les éléments à l'écran avec un pointeur animé", isOn: $pointing)
                Toggle("Lire les réponses à voix haute", isOn: $speak)
                Picker("Langue de la voix", selection: $language) {
                    Text("Français").tag("fr-FR")
                    Text("English (US)").tag("en-US")
                    Text("English (UK)").tag("en-GB")
                    Text("Español").tag("es-ES")
                    Text("Deutsch").tag("de-DE")
                    Text("Italiano").tag("it-IT")
                }
            }
        }
        .formStyle(.grouped)
        .scrollContentBackground(.hidden)
    }
}

// MARK: - Intelligence

private struct IntelligenceSettings: View {
    @AppStorage(PrefKey.model) private var model = ModelChoice.opus.rawValue
    @AppStorage(PrefKey.effort) private var effort = "low"
    @AppStorage(PrefKey.customInstructions) private var custom = ""
    @AppStorage(PrefKey.humanize) private var humanize = false
    @AppStorage(Provider.prefKey) private var providerID = Provider.anthropic.rawValue
    @AppStorage(PrefKey.rateLimitEnabled) private var rateLimit = false
    @AppStorage(PrefKey.rateLimitPerMinute) private var rateCount = 10
    @AppStorage(PrefKey.rateLimitPeriod) private var ratePeriod = 1
    @AppStorage(PrefKey.rateLimitUnit) private var rateUnit = RateUnit.minute.rawValue
    @AppStorage(PrefKey.rateLimitMinGap) private var rateGap = 0

    private var provider: Provider { Provider(rawValue: providerID) ?? .anthropic }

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
                Picker("Répondre avec", selection: $providerID) {
                    ForEach(Provider.allCases) { Text($0.label).tag($0.rawValue) }
                }
            } header: {
                Text("Fournisseur")
            } footer: {
                Text("Claude a toutes les fonctions. Les autres répondent à tes questions et voient ton écran si le modèle lit les images ; la recherche web et le mode Agent restent avec Claude (clé Anthropic).")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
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
                Toggle("Limiter les appels à l'API", isOn: $rateLimit)
                if rateLimit {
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
                    Text(rateSummary)
                        .font(.system(size: 11.5))
                        .foregroundStyle(.secondary)
                    HStack(spacing: 6) {
                        Text("Préréglages :").font(.system(size: 11.5)).foregroundStyle(.secondary)
                        ForEach(Self.ratePresets, id: \.title) { p in
                            Button(p.title) { rateCount = p.count; ratePeriod = p.period; rateUnit = p.unit.rawValue; rateGap = p.gap }
                                .controlSize(.small)
                        }
                    }
                }
            } header: {
                Text("Limite d'appels")
            } footer: {
                Text("Désactivée par défaut. Au-delà de la limite, la demande suivante attend qu'une place se libère au lieu d'échouer. Compte tout : questions, recherches, chaque étape de l'agent et les tâches en arrière-plan.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }

            Section {
                ModeToggle(isOn: $humanize, symbol: "scribble", title: "Humanize",
                           detail: "2 ou 3 phrases, naturelles et humaines, un peu générales et approximatives, comme écrites rapidement, mais toujours correctes. Pas de liste, pas de jargon, pas de tournures d'IA.")
            } header: {
                Text("Style des réponses")
            } footer: {
                Text("Aussi accessible avec le bouton \(Image(systemName: "scribble")) de la barre, le menu ✦, et l'action rapide « Humaniser » pour réécrire un texte sélectionné.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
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
                Text("Appliquées à chaque question, avant le style par défaut.")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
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

    private func load() {
        loading = true
        status = "Chargement des modèles…"
        Task { @MainActor in
            defer { loading = false }
            do {
                let list = try await CompatClient.listModels(provider: provider, key: provider.key)
                models = list
                status = list.isEmpty ? "Le fournisseur n'a renvoyé aucun modèle."
                    : "\(list.count) modèles : choisis-en un avec le bouton à côté du champ, de préférence un qui lit les images (vision)."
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
