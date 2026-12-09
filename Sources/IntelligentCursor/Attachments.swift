import AppKit
import PDFKit

/// Fichier ou dossier joint à une question (glissé sur la bulle, choisi avec le trombone, ou sélectionné
/// dans le Finder au moment où l'on appelle l'app).
struct Attachment: Hashable, Identifiable, Sendable {
    let url: URL
    let isFolder: Bool
    var id: String { url.path }
    var name: String { FileManager.default.displayName(atPath: url.path) }

    init?(url: URL) {
        var dir: ObjCBool = false
        guard url.isFileURL, FileManager.default.fileExists(atPath: url.path, isDirectory: &dir) else { return nil }
        self.url = url.standardizedFileURL
        // Un paquet (.app, .key…) est traité comme un fichier.
        isFolder = dir.boolValue && !NSWorkspace.shared.isFilePackage(atPath: url.path)
    }

    var symbol: String {
        if isFolder { return "folder.fill" }
        let ext = url.pathExtension.lowercased()
        if Attachments.imageExtensions.contains(ext) { return "photo" }
        if ext == "pdf" { return "doc.richtext" }
        return "doc.text"
    }
}

/// Contenu des pièces jointes, prêt à envoyer : texte, images et PDF.
enum AttachmentPart: Sendable {
    case text(String)
    case image(name: String, mime: String, data: Data)
    case pdf(name: String, data: Data, text: String?)
}

enum Attachments {
    static let imageExtensions: Set<String> = ["png", "jpg", "jpeg", "gif", "webp", "heic", "heif", "tiff", "tif", "bmp"]

    private static let textExtensions: Set<String> = [
        "txt", "md", "markdown", "csv", "tsv", "json", "xml", "yaml", "yml", "ini", "cfg", "conf", "config", "log",
        "toml", "properties", "env", "c", "h", "cpp", "hpp", "cc", "cs", "java", "kt", "swift", "py", "rb", "go", "rs",
        "php", "js", "mjs", "cjs", "ts", "tsx", "jsx", "vue", "svelte", "html", "htm", "css", "scss", "sass", "less",
        "sh", "bash", "zsh", "ps1", "psm1", "bat", "cmd", "sql", "r", "m", "mm", "lua", "pl", "dart", "scala", "gradle",
        "cmake", "mk", "tex", "bib", "srt", "vtt", "svg", "ipynb", "csproj", "sln", "plist", "gitignore", "dockerfile",
        "tf", "hcl", "nix", "asm", "s", "v", "vhd", "vhdl", "ino", "pde", "lisp", "clj", "ex", "exs", "erl", "hs", "ml",
        "fs", "vb", "pas", "strings", "entitlements", "xcconfig", "pbxproj", "resolved",
    ]
    /// Documents lus par AppKit (texte extrait).
    private static let richExtensions: [String: NSAttributedString.DocumentType] = [
        "docx": .officeOpenXML, "doc": .docFormat, "rtf": .rtf, "rtfd": .rtfd, "odt": .openDocument,
    ]
    private static let skippedFolders: Set<String> = [
        ".git", ".svn", ".hg", "node_modules", "bin", "obj", ".vs", ".idea", ".vscode", "__pycache__", ".venv", "venv",
        "env", ".build", "build", "dist", "target", "DerivedData", "Pods", ".gradle", ".next", ".nuxt", ".cache",
        "packages", "vendor", ".terraform", ".swiftpm",
    ]

    // Limites (une requête Claude fait au plus 32 Mo).
    private static let maxFileChars = 250_000, maxTextChars = 700_000, maxTreeEntries = 400, maxWalk = 4000
    private static let maxImages = 8, maxPDFs = 5
    private static let maxPDFBytes = 20_000_000, maxBinaryBytes = 22_000_000

    private final class Budget {
        var textChars = 0, images = 0, pdfs = 0, binary = 0
    }

    /// Lit les pièces jointes (disque) : à appeler hors du fil principal.
    static func read(_ items: [Attachment]) -> [AttachmentPart] {
        guard !items.isEmpty else { return [] }
        let b = Budget()
        var parts: [AttachmentPart] = []
        let kind = items.count > 1 ? "files/folders" : items[0].isFolder ? "folder" : "file"
        parts.append(.text("The user attached the following \(kind) (\"this file\", \"ce dossier\", \"le PDF\"… refers to them). Paths are on the user's Mac:\n"
            + items.map { "- \($0.url.path)\($0.isFolder ? "/ (folder)" : "")" }.joined(separator: "\n")))
        for item in items {
            if item.isFolder { readFolder(item.url, into: &parts, b) }
            else { _ = readFile(item.url, label: item.url.path, into: &parts, b, explicitly: true) }
        }
        return parts
    }

    private static func readFolder(_ root: URL, into parts: inout [AttachmentPart], _ b: Budget) {
        let fm = FileManager.default
        var files: [(url: URL, rel: String)] = []
        var tree = ""
        var entries = 0, walked = 0
        var truncated = false

        func walk(_ dir: URL, depth: Int, prefix: String) {
            guard let children = try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.isDirectoryKey, .fileSizeKey, .isSymbolicLinkKey],
                                                            options: [.skipsHiddenFiles]) else { return }
            let sorted = children.sorted { a, c in
                let da = (try? a.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) ?? false
                let dc = (try? c.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) ?? false
                return da != dc ? da : a.lastPathComponent.localizedStandardCompare(c.lastPathComponent) == .orderedAscending
            }
            for c in sorted {
                walked += 1
                if walked > maxWalk { truncated = true; return }
                let values = try? c.resourceValues(forKeys: [.isDirectoryKey, .fileSizeKey, .isSymbolicLinkKey])
                let indent = String(repeating: "  ", count: depth)
                if values?.isDirectory == true && !fm.isPackage(c) {
                    let skip = skippedFolders.contains(c.lastPathComponent) || values?.isSymbolicLink == true
                    if entries < maxTreeEntries { tree += "\(indent)\(c.lastPathComponent)/\(skip ? " (skipped)" : "")\n" } else { truncated = true }
                    entries += 1
                    if !skip && depth < 12 { walk(c, depth: depth + 1, prefix: prefix + c.lastPathComponent + "/") }
                } else {
                    if entries < maxTreeEntries { tree += "\(indent)\(c.lastPathComponent) (\(size(values?.fileSize ?? 0)))\n" } else { truncated = true }
                    entries += 1
                    files.append((c, prefix + c.lastPathComponent))
                }
            }
        }
        walk(root, depth: 0, prefix: "")
        if truncated { tree += "… (more entries not listed)\n" }
        parts.append(.text("<folder path=\"\(root.path)\">\n\(tree)</folder>"))

        // Contenu : d'abord les fichiers importants (README, énoncé, PDF…), puis le reste dans la limite du budget.
        var omitted: [String] = []
        let ordered = files.sorted { a, c in
            let pa = priority(a.url), pc = priority(c.url)
            if pa != pc { return pa < pc }
            return fileSize(a.url) < fileSize(c.url)
        }
        for f in ordered {
            if !readFile(f.url, label: f.rel, into: &parts, b, explicitly: false) { omitted.append(f.rel) }
        }
        if !omitted.isEmpty {
            let list = omitted.prefix(60).joined(separator: ", ") + (omitted.count > 60 ? "… (+\(omitted.count - 60))" : "")
            parts.append(.text("Contents not included (binary, too large or over the size budget): \(list). Ask the user, or (in agent mode) open them, if you need them."))
        }
    }

    private static func priority(_ url: URL) -> Int {
        let n = url.lastPathComponent.lowercased()
        if ["readme", "consigne", "enonce", "énoncé", "tp"].contains(where: { n.hasPrefix($0) }) { return 0 }
        let ext = url.pathExtension.lowercased()
        if ext == "pdf" || richExtensions[ext] != nil { return 1 }
        if textExtensions.contains(ext) { return 2 }
        return 3
    }

    private static func fileSize(_ url: URL) -> Int { (try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0 }

    /// Ajoute le contenu d'un fichier. Renvoie false s'il n'a pas été inclus.
    private static func readFile(_ url: URL, label: String, into parts: inout [AttachmentPart], _ b: Budget, explicitly: Bool) -> Bool {
        let ext = url.pathExtension.lowercased()
        let length = fileSize(url)
        func skip(_ reason: String) -> Bool {
            if explicitly { parts.append(.text("<file path=\"\(url.path)\">(content not included: \(reason))</file>")) }
            return false
        }
        if imageExtensions.contains(ext) {
            guard b.images < maxImages, b.binary < maxBinaryBytes else { return skip("image limit reached") }
            guard let (mime, data) = prepareImage(url, ext: ext) else { return skip("unreadable image") }
            b.images += 1
            b.binary += data.count
            parts.append(.text("Image \(label):"))
            parts.append(.image(name: url.lastPathComponent, mime: mime, data: data))
            return true
        }
        if ext == "pdf" {
            guard b.pdfs < maxPDFs, length <= maxPDFBytes, b.binary + length <= maxBinaryBytes,
                  let data = try? Data(contentsOf: url) else { return skip("PDF too large or too many PDFs (\(size(length)))") }
            b.pdfs += 1
            b.binary += data.count
            parts.append(.text("PDF \(label):"))
            parts.append(.pdf(name: url.lastPathComponent, data: data, text: PDFDocument(data: data)?.string))
            return true
        }
        var text: String?
        if let type = richExtensions[ext] {
            text = (try? NSAttributedString(url: url, options: [.documentType: type], documentAttributes: nil))?.string
        } else if textExtensions.contains(ext) || (length < 2_000_000 && looksLikeText(url)) {
            text = readText(url)
        }
        guard var text else { return skip("binary file, \(size(length))") }
        guard b.textChars < maxTextChars else { return skip("text budget reached") }
        let room = min(maxFileChars, maxTextChars - b.textChars)
        let cut = text.count > room
        if cut { text = String(text.prefix(room)) }
        b.textChars += text.count
        parts.append(.text("<file path=\"\(label)\">\n\(text)\(cut ? "\n… (truncated)" : "")\n</file>"))
        return true
    }

    private static func size(_ bytes: Int) -> String {
        ByteCountFormatter.string(fromByteCount: Int64(bytes), countStyle: .file)
    }

    private static func looksLikeText(_ url: URL) -> Bool {
        guard let h = try? FileHandle(forReadingFrom: url) else { return false }
        defer { try? h.close() }
        let data = (try? h.read(upToCount: 8192)) ?? Data()
        if data.isEmpty { return true }
        if data.contains(0) { return false }
        // Une séquence UTF-8 coupée à la fin est tolérée.
        for trim in 0...min(3, data.count - 1) where String(data: data.dropLast(trim), encoding: .utf8) != nil { return true }
        return false
    }

    private static func readText(_ url: URL) -> String? {
        guard let data = try? Data(contentsOf: url) else { return nil }
        return String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1)
    }

    /// Image telle quelle si elle est petite et dans un format accepté, sinon réduite (1600 px) en JPEG.
    private static func prepareImage(_ url: URL, ext: String) -> (String, Data)? {
        guard let data = try? Data(contentsOf: url), let rep = NSBitmapImageRep(data: data) else { return nil }
        let mime: String? = switch ext {
            case "png": "image/png"
            case "jpg", "jpeg": "image/jpeg"
            case "gif": "image/gif"
            case "webp": "image/webp"
            default: nil
        }
        if let mime, data.count < 3_500_000, rep.pixelsWide <= 2000, rep.pixelsHigh <= 2000 { return (mime, data) }
        let scale = min(1, 1600 / CGFloat(max(rep.pixelsWide, rep.pixelsHigh)))
        let w = max(1, Int(CGFloat(rep.pixelsWide) * scale)), h = max(1, Int(CGFloat(rep.pixelsHigh) * scale))
        guard let cg = rep.cgImage,
              let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        ctx.interpolationQuality = .high
        ctx.setFillColor(.white)
        ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
        ctx.draw(cg, in: CGRect(x: 0, y: 0, width: w, height: h))
        guard let scaled = ctx.makeImage(),
              let jpeg = NSBitmapImageRep(cgImage: scaled).representation(using: .jpeg, properties: [.compressionFactor: 0.85])
        else { return nil }
        return ("image/jpeg", jpeg)
    }

    // MARK: Formats d'envoi

    /// Blocs pour l'API Claude (texte, image, document PDF).
    static func claudeBlocks(_ parts: [AttachmentPart]) -> [[String: Any]] {
        parts.map { p -> [String: Any] in
            switch p {
            case .text(let t):
                return ["type": "text", "text": t]
            case .image(_, let mime, let data):
                return ["type": "image", "source": ["type": "base64", "media_type": mime, "data": data.base64EncodedString()]]
            case .pdf(let name, let data, _):
                return ["type": "document", "title": name,
                        "source": ["type": "base64", "media_type": "application/pdf", "data": data.base64EncodedString()]]
            }
        }
    }

    /// Pour les autres fournisseurs : tout le texte (PDF compris, extrait), et les images à part.
    static func compatParts(_ parts: [AttachmentPart]) -> (text: String, images: [(mime: String, data: Data)]) {
        var text = ""
        var images: [(String, Data)] = []
        for p in parts {
            switch p {
            case .text(let t): text += t + "\n\n"
            case .image(_, let mime, let data): images.append((mime, data)); text += "(image attached below)\n\n"
            case .pdf(let name, _, let extracted):
                if let extracted, !extracted.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    text += "<file path=\"\(name)\">\n\(String(extracted.prefix(maxFileChars)))\n</file>\n\n"
                } else {
                    text += "(PDF \(name): no extractable text — it may be scanned. Switch to Claude to read it.)\n\n"
                }
            }
        }
        return (text.trimmingCharacters(in: .whitespacesAndNewlines), images)
    }
}

private extension FileManager {
    func isPackage(_ url: URL) -> Bool { NSWorkspace.shared.isFilePackage(atPath: url.path) }
}

/// Fichiers et dossiers sélectionnés dans le Finder au premier plan.
enum FinderSelection {
    /// À appeler sur le fil principal, avant que la bulle prenne le premier plan.
    @MainActor
    static func read() -> [URL] {
        guard NSWorkspace.shared.frontmostApplication?.bundleIdentifier == "com.apple.finder" else { return [] }
        let source = """
        tell application "Finder"
            set out to ""
            repeat with i in (get selection)
                try
                    set out to out & POSIX path of (i as alias) & linefeed
                end try
            end repeat
            return out
        end tell
        """
        var error: NSDictionary?
        guard let script = NSAppleScript(source: source) else { return [] }
        let result = script.executeAndReturnError(&error)
        if let error {
            log.notice("Sélection du Finder illisible : \(error[NSAppleScript.errorMessage] as? String ?? "?", privacy: .public)")
            return []
        }
        let urls = (result.stringValue ?? "").split(separator: "\n").map { URL(fileURLWithPath: String($0)) }
        if !urls.isEmpty { log.notice("Sélection du Finder : \(urls.count, privacy: .public) élément(s)") }
        return Array(urls.prefix(50))
    }
}
