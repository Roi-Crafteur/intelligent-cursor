import AppKit
import os

/// Journal de diagnostic. Chaque ligne part dans le journal système
/// (`log stream --predicate 'subsystem == "app.intelligentcursor.mac"'`) et dans
/// ~/Library/Logs/Intelligent Cursor/app.log, que Réglages › Journal affiche et exporte.
/// Jamais de clé API ni de texte tapé : seulement des événements et des erreurs.
let log = AppLog()

struct AppLog {
    private static let os = Logger(subsystem: "app.intelligentcursor.mac", category: "app")

    func notice(_ m: LogMessage) { Self.os.notice("\(m.text, privacy: .public)"); LogFile.shared.write("INFO", m.text) }
    func info(_ m: LogMessage) { notice(m) }
    func error(_ m: LogMessage) { Self.os.error("\(m.text, privacy: .public)"); LogFile.shared.write("ERREUR", m.text) }
    /// Détails supplémentaires, écrits seulement si « Journal détaillé » est activé.
    func debug(_ m: LogMessage) {
        guard Prefs.verboseLog else { return }
        Self.os.debug("\(m.text, privacy: .public)")
        LogFile.shared.write("DÉTAIL", m.text)
    }
}

/// Message construit comme pour `Logger` (`\(x, privacy: .public)` est accepté et ignoré).
struct LogMessage: ExpressibleByStringInterpolation {
    var text: String
    init(stringLiteral value: String) { text = value }
    init(stringInterpolation: Interpolation) { text = stringInterpolation.text }

    struct Interpolation: StringInterpolationProtocol {
        var text = ""
        init(literalCapacity: Int, interpolationCount: Int) { text.reserveCapacity(literalCapacity * 2) }
        mutating func appendLiteral(_ s: String) { text += s }
        mutating func appendInterpolation<T>(_ v: T, privacy: OSLogPrivacy = .public) { text += String(describing: v) }
        mutating func appendInterpolation<T>(_ v: T?, privacy: OSLogPrivacy = .public) { text += v.map { String(describing: $0) } ?? "nil" }
    }
}

final class LogFile: @unchecked Sendable {
    static let shared = LogFile()

    let url: URL
    private let queue = DispatchQueue(label: "app.intelligentcursor.log")
    private let formatter: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HH:mm:ss.SSS"
        return f
    }()
    private var handle: FileHandle?

    private init() {
        let dir = FileManager.default.urls(for: .libraryDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Logs/Intelligent Cursor", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        url = dir.appendingPathComponent("app.log")
        rotateIfNeeded()
    }

    func write(_ level: String, _ message: String) {
        let line = "\(formatter.string(from: Date())) [\(level)] \(message)\n"
        queue.async { [self] in
            if handle == nil {
                if !FileManager.default.fileExists(atPath: url.path) {
                    FileManager.default.createFile(atPath: url.path, contents: nil)
                }
                handle = try? FileHandle(forWritingTo: url)
                _ = try? handle?.seekToEnd()
            }
            try? handle?.write(contentsOf: Data(line.utf8))
        }
    }

    /// Le contenu actuel (après les écritures en attente).
    func read() -> String {
        queue.sync {
            try? handle?.synchronize()
            return (try? String(contentsOf: url, encoding: .utf8)) ?? ""
        }
    }

    func clear() {
        queue.sync {
            try? handle?.close()
            handle = nil
            try? Data().write(to: url)
        }
    }

    /// Au-delà de 2 Mo, on garde la seconde moitié.
    private func rotateIfNeeded() {
        guard let size = (try? FileManager.default.attributesOfItem(atPath: url.path))?[.size] as? Int,
              size > 2_000_000, let data = try? Data(contentsOf: url) else { return }
        var tail = data.suffix(1_000_000)
        if let nl = tail.firstIndex(of: 10) { tail = tail[(nl + 1)...] }
        try? Data(tail).write(to: url)
    }
}
