import AppKit
import Combine
import SwiftUI

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private let state = AppState()
    private var assistant: Assistant!
    private var silent: SilentQuestion!
    private let hotkeys = HotkeyMonitor()
    private var statusItem: NSStatusItem!
    private var settingsWindow: NSWindow?
    private var historyWindow: NSWindow?
    private let discreetItem = NSMenuItem(title: "Mode discret", action: nil, keyEquivalent: "")
    private let backgroundItem = NSMenuItem(title: "Arrêter les tâches en arrière-plan", action: nil, keyEquivalent: "")
    private let privateItem = NSMenuItem(title: "Mode privé", action: nil, keyEquivalent: "")
    private let humanizeItem = NSMenuItem(title: "Humanize", action: nil, keyEquivalent: "")
    private let agentItem = NSMenuItem(title: "Mode Agent (jusqu'à fermeture)", action: nil, keyEquivalent: "")
    private let agentAutoItem = NSMenuItem(title: "Agent : agir sans demander", action: nil, keyEquivalent: "")
    private let statusLine = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private var subscriptions = Set<AnyCancellable>()

    func applicationDidFinishLaunching(_ notification: Notification) {
        Prefs.registerDefaults()
        // Sécurité : le Mode Agent n'est jamais réactivé tout seul au lancement.
        Prefs.agentMode = false
        assistant = Assistant(state: state)
        assistant.openSettings = { [weak self] in self?.showSettings() }
        silent = SilentQuestion(state: state)

        hotkeys.onHoldStart = { [weak self] in self?.assistant.holdStarted() }
        hotkeys.onHoldEnd = { [weak self] in self?.assistant.holdEnded() }
        hotkeys.onHoldCancel = { [weak self] in self?.assistant.holdCancelled() }
        hotkeys.onTap = { [weak self] in self?.assistant.tapped() }
        hotkeys.onMouseDown = { [weak self] p in
            self?.silent.mouseDown(p)
            self?.assistant.outsideClick(p)
        }
        hotkeys.onCommand = { [weak self] c in self?.perform(c) }
        // Contextes actifs : une commande n'est interceptée que si elle a un sens à cet instant
        // (Fermer quand la bulle est visible, Copier quand une réponse est affichée…).
        // Recalculés après chaque changement d'état (les @Published émettent avant d'être modifiés)
        // ou de réglage (la question silencieuse n'est interceptée que si elle est activée).
        state.objectWillChange.map { _ in () }
            .merge(with: NotificationCenter.default.publisher(for: UserDefaults.didChangeNotification).map { _ in () })
            .receive(on: DispatchQueue.main)
            .sink { [weak self] in self?.updateScopes() }
            .store(in: &subscriptions)
        updateScopes()

        setupMainMenu()
        setupStatusItem()

        // L'interception du clavier exige l'Accessibilité : on réessaie jusqu'à ce qu'elle soit accordée.
        log.notice("Démarrage — version \(Updater.shared.currentVersion), macOS \(ProcessInfo.processInfo.operatingSystemVersionString)")
        NSSetUncaughtExceptionHandler { e in
            LogFile.shared.write("PLANTAGE", "\(e.name.rawValue) : \(e.reason ?? "") \n\(e.callStackSymbols.prefix(25).joined(separator: "\n"))")
            _ = LogFile.shared.read()
        }
        log.notice("Accessibilité : \(HotkeyMonitor.isTrusted, privacy: .public), écran : \(ScreenCapturer.hasPermission, privacy: .public)")
        if !hotkeys.start() {
            HotkeyMonitor.requestTrust()
            Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] timer in
                onMainThread {
                    guard let self else { timer.invalidate(); return }
                    if self.hotkeys.start() { timer.invalidate() }
                }
            }
        }
        if !ScreenCapturer.hasPermission { ScreenCapturer.requestPermission() }
        Updater.shared.start()
        if !Provider.hasCredentials || !HotkeyMonitor.isTrusted || !ScreenCapturer.hasPermission { showSettings() }
    }

    /// Menu principal invisible (app de barre des menus) : indispensable pour que
    /// ⌘V, ⌘C, ⌘A, ⌘Z fonctionnent dans les champs de texte.
    private func setupMainMenu() {
        let main = NSMenu()
        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "Quitter Intelligent Cursor", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu
        main.addItem(appItem)

        let editItem = NSMenuItem()
        let edit = NSMenu(title: "Édition")
        edit.addItem(withTitle: "Annuler", action: Selector(("undo:")), keyEquivalent: "z")
        let redo = edit.addItem(withTitle: "Rétablir", action: Selector(("redo:")), keyEquivalent: "z")
        redo.keyEquivalentModifierMask = [.command, .shift]
        edit.addItem(.separator())
        edit.addItem(withTitle: "Couper", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: "Copier", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "Coller", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: "Tout sélectionner", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editItem.submenu = edit
        main.addItem(editItem)
        NSApp.mainMenu = main
    }

    private func setupStatusItem() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = statusItem.button {
            button.image = NSImage(systemSymbolName: "cursorarrow.rays", accessibilityDescription: "Intelligent Cursor")
        }
        let menu = NSMenu()
        menu.delegate = self
        statusLine.target = self
        menu.addItem(statusLine)
        menu.addItem(.separator())
        menu.addItem(item("Poser une question écrite", #selector(askTyped)))
        menu.addItem(item("Nouvelle conversation", #selector(newConversation)))
        menu.addItem(item("Historique…", #selector(openHistory), key: "y"))
        backgroundItem.target = self
        backgroundItem.action = #selector(stopBackground)
        menu.addItem(backgroundItem)
        menu.addItem(.separator())
        for (i, sel) in [(discreetItem, #selector(toggleDiscreet)), (privateItem, #selector(togglePrivate)),
                         (humanizeItem, #selector(toggleHumanize)),
                         (agentItem, #selector(toggleAgentMode)), (agentAutoItem, #selector(toggleAgentAuto))] {
            i.target = self
            i.action = sel
            menu.addItem(i)
        }
        menu.addItem(.separator())
        menu.addItem(item("Réglages…", #selector(openSettingsAction), key: ","))
        menu.addItem(item("Rechercher des mises à jour…", #selector(checkUpdates)))
        menu.addItem(item("Quitter Intelligent Cursor", #selector(quit), key: "q"))
        statusItem.menu = menu
    }

    private func item(_ title: String, _ sel: Selector, key: String = "") -> NSMenuItem {
        let i = NSMenuItem(title: title, action: sel, keyEquivalent: key)
        i.target = self
        return i
    }

    /// Rouvrir l'app (Finder, Launchpad, Spotlight) affiche les réglages.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showSettings()
        return false
    }

    @objc private func checkUpdates() {
        Task { await Updater.shared.check(userInitiated: true) }
        showSettings()
    }

    func applicationWillTerminate(_ notification: Notification) {
        Updater.shared.installOnQuitIfReady()
    }

    @objc private func askTyped() {
        // Laisse le menu se fermer avant de capturer l'écran.
        onMain(after: 0.25) { [weak self] in self?.assistant.tapped() }
    }

    /// Indique en haut du menu si le raccourci fonctionne réellement.
    func menuWillOpen(_ menu: NSMenu) {
        discreetItem.state = Prefs.discreet ? .on : .off
        privateItem.state = Prefs.privateMode ? .on : .off
        humanizeItem.state = Prefs.humanize ? .on : .off
        agentItem.state = Prefs.agentMode ? .on : .off
        agentAutoItem.state = Prefs.agentConfirm ? .off : .on
        let bg = BackgroundAgent.shared.count
        backgroundItem.isHidden = bg == 0
        backgroundItem.title = "Arrêter \(bg > 1 ? "les \(bg) tâches" : "la tâche") en arrière-plan"
        let keys = Prefs.shortcut.keycaps().joined(separator: " ")
        if hotkeys.isRunning {
            statusLine.title = "Raccourci actif : \(keys)"
            statusLine.image = NSImage(systemSymbolName: "checkmark.circle.fill", accessibilityDescription: nil)
            statusLine.action = nil
        } else {
            statusLine.title = "Raccourci inactif : autoriser l'Accessibilité…"
            statusLine.image = NSImage(systemSymbolName: "exclamationmark.triangle.fill", accessibilityDescription: nil)
            statusLine.action = #selector(fixAccessibility)
        }
    }

    @objc private func fixAccessibility() {
        HotkeyMonitor.requestTrust()
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    @objc private func toggleDiscreet() { Prefs.discreet.toggle(); state.discreet = Prefs.discreet }
    @objc private func togglePrivate() { Prefs.privateMode.toggle(); state.privateMode = Prefs.privateMode }
    @objc private func toggleHumanize() { Prefs.humanize.toggle(); state.humanize = Prefs.humanize }
    @objc private func toggleAgentMode() {
        Prefs.agentMode.toggle()
        if state.phase == .typing { state.agentArmed = Prefs.agentMode }
    }

    /// Exécute une commande clavier (Réglages › Commandes).
    private func updateScopes() {
        let s = state
        var scopes: Set<CommandScope> = [.global]
        if s.phase != .idle || s.silentActive { scopes.insert(.bubble) }
        if s.phase == .answering && !s.isStreaming && (!s.answer.isEmpty || s.finalAnswer != nil) { scopes.insert(.answer) }
        if s.pendingApproval != nil { scopes.insert(.approval) }
        if s.agentRunning || s.agentPaused || (s.agentCanResume && s.phase != .idle) { scopes.insert(.agent) }
        if Prefs.silentEnabled { scopes.insert(.silent) } else if silent?.isActive == true { silent.cancel() }
        if hotkeys.scopes != scopes { hotkeys.scopes = scopes }
    }

    private func perform(_ c: Command) {
        log.notice("Commande : \(c.rawValue, privacy: .public)")
        switch c {
        case .copyAnswer: assistant.copyAnswer()
        case .insertAnswer: assistant.insertAnswer()
        case .newConversation: assistant.newConversation()
        case .closeBubble: if !silent.cancel() { _ = assistant.escape() }
        case .silentAsk: silent.trigger()
        case .approveAction: _ = assistant.returnKey()
        case .pauseAgent: assistant.pauseOrResumeAgent()
        case .stopAgent: assistant.stopAgent()
        case .openBar: assistant.openTypingBar()
        case .openHistory: openHistory()
        case .openSettings: showSettings()
        case .toggleHumanize:
            toggleHumanize(); Toast.show(Prefs.humanize ? "Humanize activé" : "Humanize désactivé", symbol: c.symbol)
        case .toggleDiscreet:
            toggleDiscreet(); Toast.show(Prefs.discreet ? "Mode discret activé" : "Mode discret désactivé", symbol: c.symbol)
        case .togglePrivate:
            togglePrivate(); Toast.show(Prefs.privateMode ? "Mode privé activé" : "Mode privé désactivé", symbol: c.symbol)
        case .toggleAgentMode:
            toggleAgentMode(); Toast.show(Prefs.agentMode ? "Mode Agent activé" : "Mode Agent désactivé", symbol: c.symbol)
        default:
            if let q = c.quickAction { assistant.quickFromHotkey(q) }
        }
    }
    @objc private func toggleAgentAuto() { Prefs.agentConfirm.toggle() }

    @objc private func openHistory() {
        if historyWindow == nil {
            let w = NSWindow(contentViewController: NSHostingController(rootView: HistoryView(onResume: { [weak self] e in self?.resume(e) })))
            w.title = "Historique"
            w.styleMask = [.titled, .closable, .resizable, .miniaturizable, .fullSizeContentView]
            w.setContentSize(NSSize(width: 900, height: 600))
            w.isReleasedWhenClosed = false
            w.center()
            historyWindow = w
        }
        NSApp.activate(ignoringOtherApps: true)
        historyWindow?.makeKeyAndOrderFront(nil)
    }

    /// « Reprendre la conversation » depuis l'Historique : la fenêtre se ferme, la bulle s'ouvre au curseur.
    private func resume(_ entry: HistoryEntry) {
        historyWindow?.orderOut(nil)   // la capture d'écran montre ce qu'il y a dessous, pas l'Historique
        onMain(after: 0.25) { [weak self] in self?.assistant.resumeConversation(entry) }
    }

    @objc private func newConversation() { assistant.newConversation() }
    @objc private func stopBackground() { BackgroundAgent.shared.stopAll() }
    @objc private func openSettingsAction() { showSettings() }
    @objc private func quit() { NSApp.terminate(nil) }

    func showSettings() {
        if settingsWindow == nil {
            let w = NSWindow(contentViewController: NSHostingController(rootView: SettingsView()))
            w.title = "Intelligent Cursor"
            w.styleMask = [.titled, .closable, .fullSizeContentView]
            w.titlebarAppearsTransparent = true
            w.titleVisibility = .hidden
            w.isReleasedWhenClosed = false
            w.center()
            settingsWindow = w
        }
        NSApp.activate(ignoringOtherApps: true)
        settingsWindow?.makeKeyAndOrderFront(nil)
    }
}
