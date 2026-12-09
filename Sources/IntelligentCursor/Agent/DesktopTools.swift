import AppKit
import ApplicationServices

/// Outils du mode Agent en plus de « computer use » : lancer une app, lister / changer de fenêtre
/// (y compris sur un autre Space), exécuter une commande, taper touche par touche (VM, bureau à distance).
@MainActor
enum DesktopTools {
    static let openApp = "open_app", listWindows = "list_windows", focusWindow = "focus_window",
               runCommand = "run_command", typeKeystrokes = "type_keystrokes", readClipboard = "read_clipboard",
               writeClipboard = "write_clipboard"

    static func handles(_ name: String) -> Bool {
        [openApp, listWindows, focusWindow, runCommand, typeKeystrokes, readClipboard, writeClipboard,
         PastConversations.toolName].contains(name)
    }

    struct ToolError: LocalizedError {
        let message: String
        init(_ message: String) { self.message = message }
        var errorDescription: String? { message }
    }

    /// Définitions envoyées à Claude (outils « client », exécutés ici).
    static let definitions: [[String: Any]] = [
        tool(openApp,
             "Launch an application on this Mac by name, like searching it in Spotlight (e.g. \"Terminal\", \"iTerm\", \"UTM\", \"VirtualBox\", \"VMware Fusion\", \"Parallels Desktop\", \"Safari\", \"Google Chrome\", \"Visual Studio Code\", \"Finder\", \"Réglages Système\"). For Terminal and iTerm it opens a new window. To go back to an app that is already open, use focus_window instead.",
             [("name", "string", "App name as shown in Finder / Launchpad, or its bundle identifier.")]),
        tool(listWindows,
             "List the running apps and their open windows (app and title), including minimized ones and windows on other Spaces, and which app is active. Use it to find a window before focus_window.",
             []),
        tool(focusWindow,
             "Bring an open window to the front, restoring it if minimized and switching to its Space if needed. Matches the window title or the app name, case-insensitively (e.g. \"Ubuntu\", \"debian\", \"Terminal\", \"Safari\").",
             [("query", "string", "Part of the window title or the app name.")]),
        tool(runCommand,
             "Run a command on THIS Mac (the host, not a VM or remote machine) in a hidden shell, wait for it, and return its output and exit code. Non-interactive: stdin is closed, so pass flags that avoid prompts (no sudo password). Use it for quick local work (files, git, ping, ifconfig, ssh with a command, VBoxManage, utmctl, prlctl, scripts). For commands the user should see, or that must run inside a VM / remote session, type them into that window instead.",
             [("command", "string", "The command line to run."),
              ("shell", "string", "\"zsh\" (default) or \"bash\"."),
              ("timeout_seconds", "integer", "Maximum run time, 1-600 (use 60 unless it needs longer).")]),
        tool(typeKeystrokes,
             "Type text by pressing the real keys one by one (with Shift/Option as needed) instead of inserting characters. Use it for virtual machine consoles (UTM, VirtualBox, VMware Fusion, Parallels, QEMU), remote desktops (Windows App / Remote Desktop, Screen Sharing, VNC) and other windows where the regular `type` action produces nothing or wrong characters. \\n presses Return and \\t presses Tab.",
             [("text", "string", "Text to type.")]),
        tool(readClipboard,
             "Return what is currently on the clipboard: text exactly as copied, the list of copied files, or a copied image. Use it after selecting and copying (super+c) text you need to read precisely, such as long command output.",
             []),
        tool(writeClipboard,
             "Put text on the clipboard, replacing what was there, so it can be pasted at once (super+v) instead of typed — e.g. a long script or configuration file.",
             [("text", "string", "Text to put on the clipboard.")]),
    ]

    /// Contenu du presse-papiers pour Claude : texte, fichiers copiés ou image.
    static func clipboardContent() -> [[String: Any]] {
        let pb = NSPasteboard.general
        var content: [[String: Any]] = []
        if let urls = pb.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL], !urls.isEmpty {
            content.append(["type": "text", "text": "Copied files:\n" + urls.map(\.path).joined(separator: "\n")])
        }
        if let text = pb.string(forType: .string) {
            content.append(["type": "text", "text": text.isEmpty ? "(empty text)" : clip(text, max: 30000)])
        }
        if let image = NSImage(pasteboard: pb), let tiff = image.tiffRepresentation,
           let png = NSBitmapImageRep(data: tiff)?.representation(using: .png, properties: [:]), png.count < 4_000_000 {
            content.append(["type": "text", "text": "Copied image:"])
            content.append(["type": "image", "source": ["type": "base64", "media_type": "image/png", "data": png.base64EncodedString()]])
        }
        if content.isEmpty { content.append(["type": "text", "text": "The clipboard is empty (or holds a format that can't be read)."]) }
        return content
    }

    private static func tool(_ name: String, _ description: String, _ props: [(String, String, String)]) -> [String: Any] {
        var properties: [String: Any] = [:]
        for (n, t, d) in props { properties[n] = ["type": t, "description": d] }
        return [
            "name": name,
            "description": description,
            "input_schema": [
                "type": "object",
                "properties": properties,
                "required": props.map(\.0),
                "additionalProperties": false,
            ] as [String: Any],
            "strict": true,
            "eager_input_streaming": true,
        ]
    }

    // MARK: Lancer une app

    private static let aliases: [String: String] = [
        "terminal": "com.apple.Terminal", "console": "com.apple.Terminal", "shell": "com.apple.Terminal",
        "iterm": "com.googlecode.iterm2", "iterm2": "com.googlecode.iterm2",
        "finder": "com.apple.finder", "explorateur": "com.apple.finder", "explorateur de fichiers": "com.apple.finder",
        "reglages": "com.apple.systempreferences", "reglages systeme": "com.apple.systempreferences",
        "preferences systeme": "com.apple.systempreferences", "system settings": "com.apple.systempreferences",
        "system preferences": "com.apple.systempreferences", "parametres": "com.apple.systempreferences", "settings": "com.apple.systempreferences",
        "moniteur d'activite": "com.apple.ActivityMonitor", "activity monitor": "com.apple.ActivityMonitor",
        "gestionnaire des taches": "com.apple.ActivityMonitor", "task manager": "com.apple.ActivityMonitor",
        "textedit": "com.apple.TextEdit", "notepad": "com.apple.TextEdit", "bloc-notes": "com.apple.TextEdit",
        "partage d'ecran": "com.apple.ScreenSharing", "screen sharing": "com.apple.ScreenSharing",
        "remote desktop": "com.microsoft.rdc.macos", "bureau a distance": "com.microsoft.rdc.macos",
        "windows app": "com.microsoft.rdc.macos", "microsoft remote desktop": "com.microsoft.rdc.macos",
        "vscode": "com.microsoft.VSCode", "vs code": "com.microsoft.VSCode", "code": "com.microsoft.VSCode",
        "chrome": "com.google.Chrome",
    ]

    /// Apps dont on ouvre une nouvelle fenêtre si elles tournent déjà (en leur passant le dossier personnel).
    private static let newWindowApps: Set<String> = ["com.apple.Terminal", "com.googlecode.iterm2"]

    /// Toutes les apps installées (.app), nom affiché → URL.
    private static func installedApps() -> [(name: String, url: URL)] {
        let fm = FileManager.default
        let home = fm.homeDirectoryForCurrentUser
        let roots = ["/Applications", "/System/Applications", "/System/Library/CoreServices/Applications",
                     "/System/Library/CoreServices", home.appendingPathComponent("Applications").path]
        var result: [(String, URL)] = []
        var seen = Set<String>()
        func scan(_ dir: URL, depth: Int) {
            guard let items = try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles]) else { return }
            for url in items {
                if url.pathExtension == "app" {
                    guard seen.insert(url.resolvingSymlinksInPath().path).inserted else { continue }
                    let display = fm.displayName(atPath: url.path).replacingOccurrences(of: ".app", with: "")
                    result.append((display, url))
                    let base = url.deletingPathExtension().lastPathComponent
                    if base != display { result.append((base, url)) }
                } else if depth > 0, (try? url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true {
                    scan(url, depth: depth - 1)
                }
            }
        }
        for r in roots { scan(URL(fileURLWithPath: r), depth: r.hasSuffix("CoreServices") ? 0 : 2) }
        return result
    }

    static func launch(_ name: String) async throws -> String {
        let q = normalize(name)
        guard !q.isEmpty else { throw ToolError("Empty app name.") }
        var url: URL?
        if let id = aliases[q] { url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: id) }
        if url == nil, name.contains("."), !name.contains(" ") {
            url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: name.trimmingCharacters(in: .whitespaces))
        }
        let apps = url == nil ? installedApps() : []
        if url == nil { url = bestMatch(apps, q, \.name)?.url }
        guard let url else {
            let words = q.split(separator: " ").map(String.init).filter { $0.count > 2 }
            let close = Array(Set(apps.filter { a in words.contains { normalize(a.name).contains($0) } }.map(\.name))).sorted().prefix(15)
            throw ToolError("No app named \"\(name)\" was found." + (close.isEmpty
                ? " Try another name, or use Spotlight (super+space) to search."
                : " Similar apps: \(close.joined(separator: ", "))."))
        }

        let config = NSWorkspace.OpenConfiguration()
        config.activates = true
        let bundleID = Bundle(url: url)?.bundleIdentifier ?? ""
        let running = NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).first
        let app: NSRunningApplication
        if running != nil, newWindowApps.contains(bundleID) {
            // Terminal / iTerm déjà ouverts : une nouvelle fenêtre dans le dossier personnel.
            app = try await NSWorkspace.shared.open([FileManager.default.homeDirectoryForCurrentUser],
                                                    withApplicationAt: url, configuration: config)
        } else {
            app = try await NSWorkspace.shared.openApplication(at: url, configuration: config)
        }
        // Attend (au plus 5 s) qu'elle passe au premier plan.
        for _ in 0..<25 {
            if NSWorkspace.shared.frontmostApplication?.processIdentifier == app.processIdentifier { break }
            try await Task.sleep(for: .milliseconds(200))
        }
        try await Task.sleep(for: .milliseconds(400))
        let label = app.localizedName ?? url.deletingPathExtension().lastPathComponent
        return NSWorkspace.shared.frontmostApplication?.processIdentifier == app.processIdentifier
            ? "Launched \(label); it is now in front." : "Launched \(label); check the screenshot."
    }

    private static func bestMatch<T>(_ items: [T], _ q: String, _ name: (T) -> String) -> T? {
        let list = items.map { ($0, normalize(name($0))) }
        let tests: [(String) -> Bool] = [
            { $0 == q }, { $0.hasPrefix(q) }, { $0.contains(q) },
            { n in q.split(separator: " ").allSatisfy { n.contains($0) } },
        ]
        for test in tests {
            if let hit = list.filter({ test($0.1) }).min(by: { $0.1.count < $1.1.count }) { return hit.0 }
        }
        return nil
    }

    /// Minuscules, sans accents ni espaces superflus (« Réglages Système » = « reglages systeme »).
    static func normalize(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
            .replacingOccurrences(of: "’", with: "'")
            .split(separator: " ").joined(separator: " ")
    }

    // MARK: Fenêtres

    struct Window {
        let pid: pid_t
        let app: String
        let title: String
        let onScreen: Bool
    }

    /// Fenêtres d'apps (couche 0), y compris réduites et sur d'autres Spaces, sauf les nôtres.
    static func windows() -> [Window] {
        let own = ProcessInfo.processInfo.processIdentifier
        let regular = Set(NSWorkspace.shared.runningApplications.filter { $0.activationPolicy == .regular }.map(\.processIdentifier))
        guard let info = CGWindowListCopyWindowInfo([.optionAll, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] else { return [] }
        var result: [Window] = []
        var seen = Set<String>()
        for w in info {
            guard (w[kCGWindowLayer as String] as? Int) == 0,
                  let pid = w[kCGWindowOwnerPID as String] as? pid_t, pid != own, regular.contains(pid) else { continue }
            let title = w[kCGWindowName as String] as? String ?? ""
            let bounds = w[kCGWindowBounds as String] as? [String: CGFloat] ?? [:]
            guard (bounds["Width"] ?? 0) > 80, (bounds["Height"] ?? 0) > 60 else { continue }
            let onScreen = w[kCGWindowIsOnscreen as String] as? Bool ?? false
            // Hors écran sans titre : souvent des fenêtres internes ; on ne les garde pas.
            if title.isEmpty && !onScreen { continue }
            let app = w[kCGWindowOwnerName as String] as? String ?? "?"
            guard seen.insert("\(pid)|\(title)|\(onScreen)").inserted else { continue }
            result.append(Window(pid: pid, app: app, title: title, onScreen: onScreen))
        }
        return result
    }

    static func describeWindows() -> String {
        let front = NSWorkspace.shared.frontmostApplication
        let wins = windows()
        var lines: [String] = []
        for w in wins.prefix(60) {
            var line = "- [\(w.app)] \(w.title.isEmpty ? "(untitled)" : w.title)"
            if !w.onScreen { line += "  (minimized, hidden or on another Space)" }
            lines.append(line)
        }
        let apps = NSWorkspace.shared.runningApplications
            .filter { $0.activationPolicy == .regular && $0.processIdentifier != ProcessInfo.processInfo.processIdentifier }
            .compactMap { a in a.localizedName.map { a == front ? "\($0) (active)" : $0 } }
        var text = "Running apps: " + apps.joined(separator: ", ")
        text += lines.isEmpty ? "\n\nNo app windows found." : "\n\nWindows:\n" + lines.joined(separator: "\n")
        return text
    }

    static func focus(_ query: String) async throws -> String {
        let q = normalize(query)
        guard !q.isEmpty else { throw ToolError("Empty query.") }
        let wins = windows()
        let tests: [(Window) -> Bool] = [
            { normalize($0.title) == q || normalize($0.app) == q },
            { normalize($0.title).contains(q) },
            { normalize($0.app).contains(q) },
            { w in q.split(separator: " ").allSatisfy { normalize(w.title + " " + w.app).contains($0) } },
        ]
        var pick: Window?
        for test in tests {
            if let hit = wins.filter(test).sorted(by: { $0.onScreen && !$1.onScreen }).first { pick = hit; break }
        }
        // Pas de fenêtre correspondante : une app ouverte de ce nom (sans fenêtre visible) ?
        let app: NSRunningApplication
        var windowTitle: String?
        if let pick, let a = NSRunningApplication(processIdentifier: pick.pid) {
            app = a
            windowTitle = pick.title.isEmpty ? nil : pick.title
        } else if let a = bestMatch(NSWorkspace.shared.runningApplications.filter { $0.activationPolicy == .regular },
                                    q, { $0.localizedName ?? "" }) {
            app = a
        } else {
            throw ToolError("No open window matches \"\(query)\".\n\(describeWindows())")
        }

        // Accessibilité : sort la fenêtre du Dock et la place devant les autres fenêtres de l'app.
        let ax = AXUIElementCreateApplication(app.processIdentifier)
        var value: CFTypeRef?
        if AXUIElementCopyAttributeValue(ax, kAXWindowsAttribute as CFString, &value) == .success,
           let axWindows = value as? [AXUIElement] {
            let target = axWindows.first { w in
                guard let windowTitle else { return true }
                var t: CFTypeRef?
                AXUIElementCopyAttributeValue(w, kAXTitleAttribute as CFString, &t)
                return (t as? String) == windowTitle
            } ?? (windowTitle == nil ? nil : axWindows.first { w in
                var t: CFTypeRef?
                AXUIElementCopyAttributeValue(w, kAXTitleAttribute as CFString, &t)
                return normalize(t as? String ?? "").contains(q)
            })
            if let target {
                AXUIElementSetAttributeValue(target, kAXMinimizedAttribute as CFString, kCFBooleanFalse)
                AXUIElementPerformAction(target, kAXRaiseAction as CFString)
                AXUIElementSetAttributeValue(target, kAXMainAttribute as CFString, kCFBooleanTrue)
            }
        }
        if app.isHidden { app.unhide() }
        app.activate()
        // App sans fenêtre : la relancer en rouvre une (comme un clic sur son icône du Dock).
        if pick == nil, let url = app.bundleURL {
            let config = NSWorkspace.OpenConfiguration()
            config.activates = true
            _ = try? await NSWorkspace.shared.openApplication(at: url, configuration: config)
        }
        try await Task.sleep(for: .milliseconds(450))
        let name = app.localizedName ?? query
        let label = windowTitle.map { "\"\($0)\" (\(name))" } ?? name
        return NSWorkspace.shared.frontmostApplication?.processIdentifier == app.processIdentifier
            ? "\(label) is now in front."
            : "Tried to bring \(label) to the front; check the screenshot (Spaces: ctrl+Left/Right, Mission Control: ctrl+Up)."
    }

    // MARK: VM et bureau à distance

    private static let remoteApps = [
        "utm", "qemu", "virtualbox", "vmware", "parallels", "prl_client", "remote desktop", "windows app",
        "screen sharing", "partage d'ecran", "vnc", "anydesk", "teamviewer", "jump desktop", "royal tsx",
        "parsec", "rustdesk", "citrix", "horizon",
    ]
    private static let remoteBundles = [
        "com.utmapp.", "org.virtualbox.", "com.vmware.", "com.parallels.", "com.microsoft.rdc",
        "com.apple.ScreenSharing", "com.realvnc.", "com.philandro.anydesk", "com.teamviewer.",
        "com.p5sys.jump", "com.citrix.", "com.vmware.horizon", "org.qemu.",
    ]

    /// L'app au premier plan est une machine virtuelle ou un bureau à distance : il faut taper de vraies touches.
    static func frontmostIsRemote() -> Bool {
        guard let app = NSWorkspace.shared.frontmostApplication else { return false }
        let id = app.bundleIdentifier ?? ""
        if remoteBundles.contains(where: { id.hasPrefix($0) }) { return true }
        let n = normalize(app.localizedName ?? "")
        return remoteApps.contains { n == $0 || n.hasPrefix($0) }
    }

    // MARK: Commandes

    private final class Collector: @unchecked Sendable {
        private let lock = NSLock()
        private var data = Data()
        func append(_ d: Data) { lock.lock(); data.append(d); lock.unlock() }
        var text: String { lock.lock(); defer { lock.unlock() }; return String(decoding: data, as: UTF8.self) }
    }

    private final class Running: @unchecked Sendable {
        let process = Process()
        func stop() {
            guard process.isRunning else { return }
            let pid = process.processIdentifier
            // Les sous-processus d'abord (pkill -P), puis le shell.
            let k = Process()
            k.executableURL = URL(fileURLWithPath: "/usr/bin/pkill")
            k.arguments = ["-TERM", "-P", "\(pid)"]
            try? k.run()
            k.waitUntilExit()
            process.terminate()
            DispatchQueue.global().asyncAfter(deadline: .now() + 2) {
                if self.process.isRunning { kill(pid, SIGKILL) }
            }
        }
    }

    /// Exécute une commande sans fenêtre ; renvoie (sortie, erreurs, code) — code -1 si le délai est dépassé.
    nonisolated static func run(shell: String, command: String, timeoutSeconds: Int) async throws -> (output: String, errors: String, code: Int32) {
        let running = Running()
        let p = running.process
        p.executableURL = URL(fileURLWithPath: shell == "bash" ? "/bin/bash" : "/bin/zsh")
        // Shell de connexion : PATH complet (Homebrew…), comme dans Terminal.
        p.arguments = ["-lc", command]
        p.currentDirectoryURL = FileManager.default.homeDirectoryForCurrentUser
        p.standardInput = FileHandle.nullDevice
        var env = ProcessInfo.processInfo.environment
        env["TERM"] = "dumb"
        env["NONINTERACTIVE"] = "1"
        env["HOMEBREW_NO_AUTO_UPDATE"] = "1"
        p.environment = env
        let out = Pipe(), err = Pipe()
        p.standardOutput = out
        p.standardError = err
        let o = Collector(), e = Collector()
        out.fileHandleForReading.readabilityHandler = { h in o.append(h.availableData) }
        err.fileHandleForReading.readabilityHandler = { h in e.append(h.availableData) }
        let finished = DispatchSemaphore(value: 0)
        p.terminationHandler = { _ in finished.signal() }
        try p.run()

        let timeout = max(1, min(timeoutSeconds, 600))
        let timedOut: Bool = await withTaskCancellationHandler {
            await withCheckedContinuation { cont in
                DispatchQueue.global().async {
                    if finished.wait(timeout: .now() + .seconds(timeout)) == .timedOut {
                        running.stop()
                        _ = finished.wait(timeout: .now() + 3)
                        cont.resume(returning: true)
                    } else {
                        cont.resume(returning: false)
                    }
                }
            }
        } onCancel: {
            running.stop()
        }
        try Task.checkCancellation()
        // Laisse arriver la fin des sorties.
        try? await Task.sleep(for: .milliseconds(150))
        out.fileHandleForReading.readabilityHandler = nil
        err.fileHandleForReading.readabilityHandler = nil
        return (o.text, e.text, timedOut ? -1 : p.terminationStatus)
    }

    /// Résultat lisible pour Claude (tronqué au milieu si très long).
    static func format(_ output: String, _ errors: String, code: Int32, timeout: Int) -> String {
        let o = output.trimmingCharacters(in: .whitespacesAndNewlines)
        let e = errors.trimmingCharacters(in: .whitespacesAndNewlines)
        var s = code == -1 ? "Timed out after \(timeout) s (process killed)." : "Exit code: \(code)"
        if !o.isEmpty { s += "\n\nOutput:\n" + clip(o) }
        if !e.isEmpty { s += "\n\nErrors:\n" + clip(e, max: 4000) }
        if o.isEmpty && e.isEmpty { s += "\n(no output)" }
        return s
    }

    private static func clip(_ s: String, max: Int = 12000) -> String {
        guard s.count > max else { return s }
        let head = max / 3, tail = max - head
        return String(s.prefix(head)) + "\n… [\(s.count - max) characters omitted] …\n" + String(s.suffix(tail))
    }
}
