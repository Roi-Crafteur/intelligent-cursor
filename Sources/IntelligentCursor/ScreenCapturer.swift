import AppKit
import ScreenCaptureKit
import ImageIO
import UniformTypeIdentifiers

/// Une capture d'écran prête à envoyer à Claude.
struct CapturedFrame {
    let jpeg: Data
    /// Taille en pixels de l'image envoyée (après redimensionnement).
    let pixelSize: CGSize
    /// Cadre de l'écran capturé, en coordonnées AppKit (origine en bas à gauche).
    let screenFrame: CGRect
    /// Position du curseur dans l'image envoyée, en pixels (origine en haut à gauche).
    let cursorInImage: CGPoint?
    let capturedAt: Date

    /// Convertit un point de l'image (pixels, origine haut-gauche) en point écran AppKit.
    func screenPoint(forImagePoint p: CGPoint) -> CGPoint {
        let x = min(max(p.x, 0), pixelSize.width)
        let y = min(max(p.y, 0), pixelSize.height)
        return CGPoint(
            x: screenFrame.minX + x / pixelSize.width * screenFrame.width,
            y: screenFrame.maxY - y / pixelSize.height * screenFrame.height
        )
    }
}

/// Description de l'écran cible, relevée sur le thread principal.
struct ScreenTarget {
    let displayID: CGDirectDisplayID
    let frame: CGRect
    let scale: CGFloat

    @MainActor
    static func underMouse() -> ScreenTarget? {
        let mouse = NSEvent.mouseLocation
        let screen = NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) } ?? NSScreen.main
        guard let screen,
              let id = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID
        else { return nil }
        return ScreenTarget(displayID: id, frame: screen.frame, scale: screen.backingScaleFactor)
    }
}

enum CaptureError: LocalizedError {
    case noDisplay, encodeFailed

    var errorDescription: String? {
        switch self {
        case .noDisplay: return "Écran introuvable pour la capture."
        case .encodeFailed: return "Impossible d'encoder la capture."
        }
    }
}

enum ScreenCapturer {
    static var hasPermission: Bool { CGPreflightScreenCaptureAccess() }

    @discardableResult
    static func requestPermission() -> Bool { CGRequestScreenCaptureAccess() }

    /// Capture l'écran `target` en excluant les fenêtres de cette app.
    static func capture(_ target: ScreenTarget, mouse: CGPoint) async throws -> CapturedFrame {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        guard let display = content.displays.first(where: { $0.displayID == target.displayID })
                ?? content.displays.first else { throw CaptureError.noDisplay }

        let pid = ProcessInfo.processInfo.processIdentifier
        let mine = content.applications.filter { $0.processID == pid }
        let filter = SCContentFilter(display: display, excludingApplications: mine, exceptingWindows: [])

        let config = SCStreamConfiguration()
        config.width = Int(CGFloat(display.width) * target.scale)
        config.height = Int(CGFloat(display.height) * target.scale)
        config.showsCursor = true
        config.capturesAudio = false

        let raw = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)

        let (w, h) = fittedSize(raw.width, raw.height)
        let image = resize(raw, to: CGSize(width: w, height: h)) ?? raw
        guard let jpeg = encodeJPEG(image, quality: 0.82) else { throw CaptureError.encodeFailed }
        log.debug("Capture d'écran : \(raw.width)×\(raw.height) → \(w)×\(h), \(jpeg.count / 1024) Ko")

        let size = CGSize(width: image.width, height: image.height)
        var cursor: CGPoint? = nil
        if NSMouseInRect(mouse, target.frame, false) {
            cursor = CGPoint(
                x: ((mouse.x - target.frame.minX) / target.frame.width * size.width).rounded(),
                y: ((target.frame.maxY - mouse.y) / target.frame.height * size.height).rounded()
            )
        }
        return CapturedFrame(jpeg: jpeg, pixelSize: size, screenFrame: target.frame,
                             cursorInImage: cursor, capturedAt: Date())
    }

    /// Taille à laquelle Claude (modèles 4.7 et suivants) traite l'image : on redimensionne nous-mêmes
    /// pour que les coordonnées renvoyées correspondent exactement à l'image envoyée.
    static func fittedSize(_ width: Int, _ height: Int, maxEdge: Int = 2576, maxTokens: Int = 4784) -> (Int, Int) {
        func ceil28(_ v: Int) -> Int { (v + 27) / 28 }
        func fits(_ w: Int, _ h: Int) -> Bool {
            ceil28(w) * 28 <= maxEdge && ceil28(h) * 28 <= maxEdge && ceil28(w) * ceil28(h) <= maxTokens
        }
        if fits(width, height) { return (width, height) }
        if height > width {
            let (h, w) = fittedSize(height, width, maxEdge: maxEdge, maxTokens: maxTokens)
            return (w, h)
        }
        let aspect = Double(width) / Double(height)
        func hFor(_ w: Int) -> Int { max(Int((Double(w) / aspect).rounded(.toNearestOrEven)), 1) }
        var lo = 1, hi = width
        while lo + 1 < hi {
            let mid = (lo + hi) / 2
            if fits(mid, hFor(mid)) { lo = mid } else { hi = mid }
        }
        return (lo, hFor(lo))
    }

    private static func resize(_ image: CGImage, to size: CGSize) -> CGImage? {
        if image.width == Int(size.width) && image.height == Int(size.height) { return image }
        guard let ctx = CGContext(
            data: nil, width: Int(size.width), height: Int(size.height), bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpace(name: CGColorSpace.sRGB)!,
            bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue
        ) else { return nil }
        ctx.interpolationQuality = .high
        ctx.draw(image, in: CGRect(origin: .zero, size: size))
        return ctx.makeImage()
    }

    /// Réencode une image pour qu'elle tienne en `maxBytes` : même taille d'abord (les coordonnées que renvoie
    /// le modèle restent justes) en baissant la qualité, puis plus petite.
    static func shrink(_ data: Data, maxBytes: Int) -> Data? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil),
              let image = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return nil }
        let side = Double(max(image.width, image.height))
        var scale = 1.0
        while scale * side >= 320 {
            let size = CGSize(width: max(1, Int(Double(image.width) * scale)), height: max(1, Int(Double(image.height) * scale)))
            if let scaled = resize(image, to: size) {
                for quality in [0.7, 0.55, 0.4] {
                    if let jpeg = encodeJPEG(scaled, quality: quality), jpeg.count <= maxBytes { return jpeg }
                }
            }
            scale *= 0.8
        }
        return nil
    }

    private static func encodeJPEG(_ image: CGImage, quality: CGFloat) -> Data? {
        let data = NSMutableData()
        guard let dest = CGImageDestinationCreateWithData(data, UTType.jpeg.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(dest, image, [kCGImageDestinationLossyCompressionQuality: quality] as CFDictionary)
        guard CGImageDestinationFinalize(dest) else { return nil }
        return data as Data
    }
}
