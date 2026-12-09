import AppKit
import Security

/// Mises à jour automatiques depuis les Releases d'un dépôt GitHub (Réglages › Général › Mises à jour).
///
/// Sécurité : une mise à jour n'est installée que si l'app téléchargée est signée par le même certificat
/// que l'app actuelle (même « designated requirement ») ; sinon elle est refusée. Cela garde aussi les
/// autorisations macOS (Accessibilité, Enregistrement de l'écran) d'une version à l'autre.
@MainActor
final class Updater: ObservableObject {
    static let shared = Updater()

    @Published private(set) var status = ""
    @Published private(set) var busy = false

    private var readyApp: URL?             // nouvelle version téléchargée et vérifiée
    private var readyVersion = ""
    private var timer: Timer?

    var currentVersion: String {
        Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0"
    }

    /// Vérification au lancement (après 20 s), puis toutes les 6 h.
    func start() {
        onMain(after: 20) { [weak self] in
            Task { await self?.check(userInitiated: false) }
        }
        timer = Timer.scheduledTimer(withTimeInterval: 6 * 3600, repeats: true) { [weak self] _ in
            onMainThread { Task { await self?.check(userInitiated: false) } }
        }
    }

    func check(userInitiated: Bool) async {
        guard !busy else { return }
        if !userInitiated && !Prefs.autoUpdate { return }
        let repo = Prefs.updateRepo
        guard repo.split(separator: "/").count == 2 else {
            if userInitiated { status = "Indique d'abord le dépôt GitHub (propriétaire/nom)." }
            return
        }
        if let readyApp, FileManager.default.fileExists(atPath: readyApp.path) {
            promptInstall()
            return
        }
        busy = true
        defer { busy = false }
        status = "Recherche de mises à jour…"
        do {
            let release = try await latestRelease(repo: repo)
            guard Self.isNewer(release.version, than: currentVersion) else {
                status = "Intelligent Cursor est à jour (\(currentVersion))."
                return
            }
            status = "Téléchargement de la version \(release.version)…"
            let app = try await download(release.zip)
            try verify(app)
            readyApp = app
            readyVersion = release.version
            status = "Version \(release.version) prête à installer."
            log.notice("Mise à jour \(release.version, privacy: .public) téléchargée et vérifiée")
            promptInstall()
        } catch {
            status = "Mise à jour impossible : \(error.localizedDescription)"
            log.error("Mise à jour : \(error.localizedDescription, privacy: .public)")
        }
    }

    /// À la fermeture de l'app : installe silencieusement une version prête (choix « Plus tard »).
    func installOnQuitIfReady() {
        guard let readyApp else { return }
        try? swap(with: readyApp, relaunch: false)
    }

    // MARK: - Étapes

    private struct Release { let version: String; let zip: URL }

    private func latestRelease(repo: String) async throws -> Release {
        var req = URLRequest(url: URL(string: "https://api.github.com/repos/\(repo)/releases/latest")!,
                             timeoutInterval: 20)
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        req.setValue("IntelligentCursor-Updater", forHTTPHeaderField: "User-Agent")
        let (data, response) = try await URLSession.shared.data(for: req)
        let code = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard code == 200 else {
            throw Self.error(code == 404 ? "aucune release publiée sur \(repo)." : "GitHub a répondu \(code).")
        }
        guard let json = try JSONSerialization.jsonObject(with: data) as? [String: Any],
              let tag = json["tag_name"] as? String,
              let assets = json["assets"] as? [[String: Any]],
              let zip = assets.first(where: { ($0["name"] as? String ?? "").hasSuffix(".zip") }),
              let urlString = zip["browser_download_url"] as? String, let url = URL(string: urlString),
              url.scheme == "https"
        else { throw Self.error("la dernière release ne contient pas d'archive .zip.") }
        let version = tag.hasPrefix("v") ? String(tag.dropFirst()) : tag
        return Release(version: version, zip: url)
    }

    private func download(_ url: URL) async throws -> URL {
        let (file, response) = try await URLSession.shared.download(from: url)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw Self.error("téléchargement refusé.") }
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("IntelligentCursorUpdate-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        try Self.run("/usr/bin/ditto", ["-x", "-k", file.path, dir.path])
        guard let app = try FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil)
            .first(where: { $0.pathExtension == "app" })
        else { throw Self.error("l'archive ne contient pas d'application.") }
        _ = try? Self.run("/usr/bin/xattr", ["-dr", "com.apple.quarantine", app.path])
        return app
    }

    /// Même identifiant, même certificat que l'app en cours d'exécution, et signature intacte.
    private func verify(_ app: URL) throws {
        guard Bundle(url: app)?.bundleIdentifier == Bundle.main.bundleIdentifier else {
            throw Self.error("l'app téléchargée n'a pas le bon identifiant.")
        }
        var me: SecStaticCode?
        var requirement: SecRequirement?
        guard SecStaticCodeCreateWithPath(Bundle.main.bundleURL as CFURL, [], &me) == errSecSuccess, let me,
              SecCodeCopyDesignatedRequirement(me, [], &requirement) == errSecSuccess, let requirement else {
            throw Self.error("impossible de lire la signature de l'app actuelle.")
        }
        var code: SecStaticCode?
        guard SecStaticCodeCreateWithPath(app as CFURL, [], &code) == errSecSuccess, let code else {
            throw Self.error("l'app téléchargée n'est pas signée.")
        }
        let flags = SecCSFlags(rawValue: kSecCSCheckAllArchitectures | kSecCSStrictValidate | kSecCSCheckNestedCode)
        let result = SecStaticCodeCheckValidity(code, flags, requirement)
        guard result == errSecSuccess else {
            throw Self.error("signature différente de l'app actuelle (\(result)) : mise à jour refusée par sécurité.")
        }
    }

    private func promptInstall() {
        guard let readyApp else { return }
        let alert = NSAlert()
        alert.messageText = "Intelligent Cursor \(readyVersion) est disponible"
        alert.informativeText = "La nouvelle version est téléchargée et vérifiée. Installer maintenant redémarre l'app (quelques secondes). Sinon, elle s'installera quand tu quitteras l'app."
        alert.addButton(withTitle: "Installer et redémarrer")
        alert.addButton(withTitle: "Plus tard")
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        do {
            try swap(with: readyApp, relaunch: true)
            NSApp.terminate(nil)
        } catch {
            status = "Installation impossible : \(error.localizedDescription)"
        }
    }

    /// Un petit script attend la fin de l'app, remplace le bundle, puis relance si demandé.
    private func swap(with newApp: URL, relaunch: Bool) throws {
        let dest = Bundle.main.bundleURL.path
        let script = """
        while /bin/kill -0 "$1" 2>/dev/null; do /bin/sleep 0.2; done
        /bin/rm -rf "$2.old"
        if /bin/mv "$2" "$2.old"; then
          if /bin/mv "$3" "$2"; then /bin/rm -rf "$2.old"; else /bin/mv "$2.old" "$2"; fi
        fi
        if [ "$4" = 1 ]; then /usr/bin/open "$2"; fi
        """
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/sh")
        p.arguments = ["-c", script, "updater", "\(ProcessInfo.processInfo.processIdentifier)",
                       dest, newApp.path, relaunch ? "1" : "0"]
        try p.run()
        readyApp = nil
        log.notice("Installation de la mise à jour \(self.readyVersion, privacy: .public)")
    }

    // MARK: - Utilitaires

    static func isNewer(_ a: String, than b: String) -> Bool {
        let x = a.split(separator: ".").map { Int($0) ?? 0 }, y = b.split(separator: ".").map { Int($0) ?? 0 }
        for i in 0..<max(x.count, y.count) {
            let l = i < x.count ? x[i] : 0, r = i < y.count ? y[i] : 0
            if l != r { return l > r }
        }
        return false
    }

    @discardableResult
    private static func run(_ tool: String, _ args: [String]) throws -> Int32 {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: tool)
        p.arguments = args
        try p.run()
        p.waitUntilExit()
        guard p.terminationStatus == 0 else { throw error("\(tool) a échoué (\(p.terminationStatus)).") }
        return p.terminationStatus
    }

    private static func error(_ message: String) -> NSError {
        NSError(domain: "Updater", code: 1, userInfo: [NSLocalizedDescriptionKey: message])
    }
}
