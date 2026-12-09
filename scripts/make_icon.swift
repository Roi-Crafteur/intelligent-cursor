// Génère Resources/AppIcon.icns : un orbe aux couleurs aurore sur fond sombre.
import AppKit

func render(_ px: Int) -> Data {
    let s = CGFloat(px)
    let img = NSImage(size: NSSize(width: s, height: s))
    img.lockFocus()
    let ctx = NSGraphicsContext.current!.cgContext
    let inset = s * 0.1
    let rect = CGRect(x: inset, y: inset, width: s - 2 * inset, height: s - 2 * inset)
    let bg = NSBezierPath(roundedRect: rect, xRadius: rect.width * 0.23, yRadius: rect.width * 0.23)
    NSGradient(colors: [NSColor(red: 0.07, green: 0.06, blue: 0.16, alpha: 1),
                        NSColor(red: 0.13, green: 0.10, blue: 0.28, alpha: 1)])!.draw(in: bg, angle: -90)
    bg.addClip()
    let c = CGPoint(x: s / 2, y: s / 2)
    let colors = [NSColor(red: 0.36, green: 0.55, blue: 1, alpha: 1), NSColor(red: 0.62, green: 0.40, blue: 1, alpha: 1),
                  NSColor(red: 1, green: 0.42, blue: 0.72, alpha: 1), NSColor(red: 1, green: 0.70, blue: 0.38, alpha: 1),
                  NSColor(red: 0.30, green: 0.85, blue: 0.95, alpha: 1)]
    // halo
    let halo = CGGradient(colorsSpace: CGColorSpaceCreateDeviceRGB(),
                          colors: [colors[1].withAlphaComponent(0.7).cgColor, colors[1].withAlphaComponent(0).cgColor] as CFArray,
                          locations: [0, 1])!
    ctx.drawRadialGradient(halo, startCenter: c, startRadius: 0, endCenter: c, endRadius: s * 0.42, options: [])
    // orbe : gradient conique
    let r = s * 0.24
    ctx.saveGState()
    ctx.addEllipse(in: CGRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r))
    ctx.clip()
    let conic = CGGradient(colorsSpace: CGColorSpaceCreateDeviceRGB(),
                           colors: (colors + [colors[0]]).map { $0.cgColor } as CFArray, locations: nil)!
    ctx.drawLinearGradient(conic, start: CGPoint(x: c.x - r, y: c.y + r), end: CGPoint(x: c.x + r, y: c.y - r), options: [])
    let shine = CGGradient(colorsSpace: CGColorSpaceCreateDeviceRGB(),
                           colors: [NSColor.white.withAlphaComponent(0.95).cgColor, NSColor.white.withAlphaComponent(0).cgColor] as CFArray,
                           locations: [0, 1])!
    let sc = CGPoint(x: c.x - r * 0.3, y: c.y + r * 0.35)
    ctx.drawRadialGradient(shine, startCenter: sc, startRadius: 0, endCenter: sc, endRadius: r * 0.9, options: [])
    ctx.restoreGState()
    img.unlockFocus()
    let rep = NSBitmapImageRep(data: img.tiffRepresentation!)!
    return rep.representation(using: .png, properties: [:])!
}

let out = CommandLine.arguments[1]
let iconset = out + "/AppIcon.iconset"
try? FileManager.default.removeItem(atPath: iconset)
try! FileManager.default.createDirectory(atPath: iconset, withIntermediateDirectories: true)
for (name, px) in [("16x16", 16), ("16x16@2x", 32), ("32x32", 32), ("32x32@2x", 64), ("128x128", 128),
                   ("128x128@2x", 256), ("256x256", 256), ("256x256@2x", 512), ("512x512", 512), ("512x512@2x", 1024)] {
    try! render(px).write(to: URL(fileURLWithPath: "\(iconset)/icon_\(name).png"))
}
