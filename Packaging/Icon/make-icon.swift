// Draws Window Sill's app icon at 1024 × 1024: a window, its panes full of evening sky, resting on a
// sill, in the standard macOS rounded square. Run by Scripts/make-icon.sh, which makes AppIcon.icns.
//
//   swiftc -parse-as-library Packaging/Icon/make-icon.swift -o make-icon && ./make-icon out.png

import AppKit
import CoreGraphics

@main
enum MakeIcon {
    static let size: CGFloat = 1024

    static func main() {
        let path = CommandLine.arguments.dropFirst().first ?? "AppIcon-1024.png"
        let space = CGColorSpace(name: CGColorSpace.displayP3)!
        guard let ctx = CGContext(data: nil, width: Int(size), height: Int(size), bitsPerComponent: 8, bytesPerRow: 0,
                                  space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { exit(1) }
        // Top-left origin, as the measurements below are written.
        ctx.translateBy(x: 0, y: size)
        ctx.scaleBy(x: 1, y: -1)
        draw(in: ctx)
        guard let image = ctx.makeImage(),
              let data = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:]) else { exit(1) }
        do { try data.write(to: URL(fileURLWithPath: path)) } catch { print(error); exit(1) }
    }

    static func color(_ rgb: UInt32, _ alpha: CGFloat = 1) -> CGColor {
        CGColor(srgbRed: CGFloat((rgb >> 16) & 0xFF) / 255, green: CGFloat((rgb >> 8) & 0xFF) / 255,
                blue: CGFloat(rgb & 0xFF) / 255, alpha: alpha)
    }

    static func gradient(_ colors: [CGColor], _ locations: [CGFloat]) -> CGGradient {
        CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB), colors: colors as CFArray, locations: locations)!
    }

    static func rounded(_ rect: CGRect, _ radius: CGFloat) -> CGPath {
        CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil)
    }

    static func draw(in ctx: CGContext) {
        // The body: Apple's grid, 824 pt square inset 100 pt, corner radius about 185.
        let body = CGRect(x: 100, y: 100, width: 824, height: 824)
        let bodyPath = rounded(body, 185)

        // A soft shadow under the body, as icons sit on the Dock.
        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: 12), blur: 28, color: color(0x000000, 0.35))
        ctx.addPath(bodyPath)
        ctx.setFillColor(color(0x1B2340))
        ctx.fillPath()
        ctx.restoreGState()

        // Background: a deep slate room, lighter at the top.
        ctx.saveGState()
        ctx.addPath(bodyPath)
        ctx.clip()
        ctx.drawLinearGradient(gradient([color(0x3A4A78), color(0x1A2140)], [0, 1]),
                               start: CGPoint(x: 512, y: 100), end: CGPoint(x: 512, y: 924), options: [])
        // A faint glow behind the window.
        ctx.drawRadialGradient(gradient([color(0xFFC98A, 0.28), color(0xFFC98A, 0)], [0, 1]),
                               startCenter: CGPoint(x: 512, y: 455), startRadius: 0,
                               endCenter: CGPoint(x: 512, y: 455), endRadius: 420, options: [])
        ctx.restoreGState()

        // The window: a light frame around four panes of evening sky.
        let frame = CGRect(x: 262, y: 239, width: 500, height: 470)
        let frameThickness: CGFloat = 34
        let mullion: CGFloat = 22

        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: 10), blur: 24, color: color(0x000000, 0.35))
        ctx.addPath(rounded(frame, 40))
        ctx.setFillColor(color(0xF4F1EA))
        ctx.fillPath()
        ctx.restoreGState()

        let glass = frame.insetBy(dx: frameThickness, dy: frameThickness)
        ctx.saveGState()
        ctx.addPath(rounded(glass, 14))
        ctx.clip()
        ctx.drawLinearGradient(gradient([color(0x6FA8F5), color(0xB9C9F2), color(0xFFC59A)], [0, 0.55, 1]),
                               start: CGPoint(x: 512, y: glass.minY), end: CGPoint(x: 512, y: glass.maxY), options: [])
        // A low sun.
        ctx.drawRadialGradient(gradient([color(0xFFF4D6, 0.95), color(0xFFE2A8, 0.0)], [0, 1]),
                               startCenter: CGPoint(x: 600, y: 585), startRadius: 0,
                               endCenter: CGPoint(x: 600, y: 585), endRadius: 120, options: [])
        // A sheen across the glass.
        ctx.setFillColor(color(0xFFFFFF, 0.16))
        ctx.move(to: CGPoint(x: glass.minX, y: glass.minY + 150))
        ctx.addLine(to: CGPoint(x: glass.minX + 180, y: glass.minY))
        ctx.addLine(to: CGPoint(x: glass.minX + 270, y: glass.minY))
        ctx.addLine(to: CGPoint(x: glass.minX, y: glass.minY + 240))
        ctx.closePath()
        ctx.fillPath()
        ctx.restoreGState()

        // The mullions: a cross dividing the four panes.
        ctx.setFillColor(color(0xF4F1EA))
        ctx.fill(CGRect(x: frame.midX - mullion / 2, y: glass.minY, width: mullion, height: glass.height))
        ctx.fill(CGRect(x: glass.minX, y: glass.midY - mullion / 2, width: glass.width, height: mullion))

        // The sill: a wide ledge under the window, its top lit, its front in shade.
        let sillTop = CGRect(x: 212, y: frame.maxY - 6, width: 600, height: 40)
        let sillFront = CGRect(x: 226, y: sillTop.maxY - 4, width: 572, height: 46)
        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: 14), blur: 26, color: color(0x000000, 0.45))
        ctx.addPath(rounded(sillFront, 14))
        ctx.setFillColor(color(0xC9B89A))
        ctx.fillPath()
        ctx.restoreGState()
        ctx.addPath(rounded(sillTop, 14))
        ctx.setFillColor(color(0xFBF7EE))
        ctx.fillPath()
        // Where the top meets the front.
        ctx.setFillColor(color(0x000000, 0.10))
        ctx.fill(CGRect(x: sillFront.minX + 8, y: sillTop.maxY - 4, width: sillFront.width - 16, height: 3))
    }
}
