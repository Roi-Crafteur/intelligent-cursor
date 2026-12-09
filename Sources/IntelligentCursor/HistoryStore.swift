import AppKit
import ImageIO
import UniformTypeIdentifiers

struct HistoryEntry: Codable, Identifiable, Hashable {
    enum Kind: String, Codable { case question, agent }

    var id = UUID()
    var date = Date()
    var kind: Kind
    var question: String
    var answer: String
    var model: String
    var captures: Int
    var thumbnail: String?     // nom du fichier miniature
    /// Conversation à laquelle appartient l'échange (nil pour les anciennes entrées : échange isolé).
    var conversation: UUID?
}

/// Historique local : ~/Library/Application Support/IntelligentCursor/History (jamais envoyé ailleurs).
@MainActor
final class HistoryStore: ObservableObject {
    static let shared = HistoryStore()

    @Published private(set) var entries: [HistoryEntry] = []

    private let dir: URL
    private var index: URL { dir.appendingPathComponent("history.json") }
    private static let limit = 500

    private init() {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        dir = base.appendingPathComponent("IntelligentCursor/History", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        if let data = try? Data(contentsOf: index),
           let list = try? JSONDecoder().decode([HistoryEntry].self, from: data) {
            entries = list
        }
    }

    func add(_ entry: HistoryEntry, screenshot jpeg: Data?) {
        var e = entry
        if let jpeg, let thumb = Self.thumbnail(from: jpeg) {
            let name = "\(e.id.uuidString).jpg"
            if (try? thumb.write(to: dir.appendingPathComponent(name))) != nil { e.thumbnail = name }
        }
        entries.insert(e, at: 0)
        while entries.count > Self.limit, let last = entries.popLast() { removeFiles(of: last) }
        save()
    }

    /// Rattache une entrée (ancienne, sans conversation) à une conversation reprise.
    func link(_ id: HistoryEntry.ID, to conversation: UUID) {
        guard let i = entries.firstIndex(where: { $0.id == id }), entries[i].conversation == nil else { return }
        entries[i].conversation = conversation
        save()
    }

    func delete(_ id: HistoryEntry.ID) {
        guard let i = entries.firstIndex(where: { $0.id == id }) else { return }
        removeFiles(of: entries.remove(at: i))
        save()
    }

    func clear() {
        entries.forEach(removeFiles)
        entries.removeAll()
        save()
    }

    func thumbnailImage(for e: HistoryEntry) -> NSImage? {
        guard let name = e.thumbnail else { return nil }
        return NSImage(contentsOf: dir.appendingPathComponent(name))
    }

    private func removeFiles(of e: HistoryEntry) {
        if let name = e.thumbnail { try? FileManager.default.removeItem(at: dir.appendingPathComponent(name)) }
    }

    private func save() {
        if let data = try? JSONEncoder().encode(entries) { try? data.write(to: index, options: .atomic) }
    }

    private static func thumbnail(from jpeg: Data) -> Data? {
        guard let src = CGImageSourceCreateWithData(jpeg as CFData, nil),
              let img = CGImageSourceCreateThumbnailAtIndex(src, 0, [
                  kCGImageSourceCreateThumbnailFromImageAlways: true,
                  kCGImageSourceThumbnailMaxPixelSize: 960,
              ] as CFDictionary) else { return nil }
        let out = NSMutableData()
        guard let dest = CGImageDestinationCreateWithData(out, UTType.jpeg.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(dest, img, [kCGImageDestinationLossyCompressionQuality: 0.7] as CFDictionary)
        return CGImageDestinationFinalize(dest) ? out as Data : nil
    }
}
