// Draws Peep's app icon at 1024 × 1024: a pane of frosted glass with an eye peeping through it, over a blue-to-violet
// field, in the standard macOS rounded square. Run by Scripts/make-icon.sh, which makes AppIcon.icns.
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
        ctx.setFillColor(color(0x3B3FD0))
        ctx.fillPath()
        ctx.restoreGState()

        ctx.saveGState()
        ctx.addPath(bodyPath)
        ctx.clip()

        // The field: electric blue at the top left running to violet at the bottom right.
        ctx.drawLinearGradient(gradient([color(0x3FA2FF), color(0x5B3FE0), color(0x7A2FC8)], [0, 0.6, 1]),
                               start: CGPoint(x: 160, y: 100), end: CGPoint(x: 864, y: 924), options: [])
        // A bloom of light behind the glass.
        ctx.drawRadialGradient(gradient([color(0x9FF3FF, 0.55), color(0x9FF3FF, 0)], [0, 1]),
                               startCenter: CGPoint(x: 430, y: 420), startRadius: 0,
                               endCenter: CGPoint(x: 430, y: 420), endRadius: 460, options: [])

        // The pane: frosted glass, a shadow under it.
        let pane = CGRect(x: 232, y: 292, width: 560, height: 440)
        let panePath = rounded(pane, 84)
        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: 26), blur: 46, color: color(0x140A5A, 0.45))
        ctx.addPath(panePath)
        ctx.setFillColor(color(0xFFFFFF, 0.2))
        ctx.fillPath()
        ctx.restoreGState()

        ctx.saveGState()
        ctx.addPath(panePath)
        ctx.clip()
        // Glass: brighter at its top edge, clearer below.
        ctx.drawLinearGradient(gradient([color(0xFFFFFF, 0.5), color(0xFFFFFF, 0.16), color(0xFFFFFF, 0.1)], [0, 0.45, 1]),
                               start: CGPoint(x: 512, y: pane.minY), end: CGPoint(x: 512, y: pane.maxY), options: [])
        // A diagonal sheen across the upper left.
        ctx.move(to: CGPoint(x: pane.minX, y: pane.minY))
        ctx.addLine(to: CGPoint(x: pane.minX + 330, y: pane.minY))
        ctx.addLine(to: CGPoint(x: pane.minX, y: pane.minY + 250))
        ctx.closePath()
        ctx.setFillColor(color(0xFFFFFF, 0.2))
        ctx.fillPath()
        ctx.restoreGState()
        // Its edge.
        ctx.addPath(panePath)
        ctx.setStrokeColor(color(0xFFFFFF, 0.7))
        ctx.setLineWidth(5)
        ctx.strokePath()

        // The window's three dots.
        for (i, shade) in [0.85, 0.6, 0.6].enumerated() {
            let c = CGPoint(x: pane.minX + 62 + CGFloat(i) * 48, y: pane.minY + 58)
            ctx.setFillColor(color(0xFFFFFF, shade))
            ctx.fillEllipse(in: CGRect(x: c.x - 14, y: c.y - 14, width: 28, height: 28))
        }

        // The peep: an eye in the glass, an almond with a bright iris.
        let eye = CGPoint(x: pane.midX, y: pane.midY + 44)
        let almond = CGMutablePath()
        almond.move(to: CGPoint(x: eye.x - 168, y: eye.y))
        almond.addQuadCurve(to: CGPoint(x: eye.x + 168, y: eye.y), control: CGPoint(x: eye.x, y: eye.y - 190))
        almond.addQuadCurve(to: CGPoint(x: eye.x - 168, y: eye.y), control: CGPoint(x: eye.x, y: eye.y + 190))
        almond.closeSubpath()
        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: 10), blur: 24, color: color(0x140A5A, 0.4))
        ctx.addPath(almond)
        ctx.setFillColor(color(0xFFFFFF, 0.96))
        ctx.fillPath()
        ctx.restoreGState()
        ctx.saveGState()
        ctx.addPath(almond)
        ctx.clip()
        // The iris, a little off centre: it is looking at something.
        let iris = CGPoint(x: eye.x + 22, y: eye.y + 2)
        ctx.addEllipse(in: CGRect(x: iris.x - 84, y: iris.y - 84, width: 168, height: 168))
        ctx.clip()
        ctx.drawRadialGradient(gradient([color(0x8FFFE8), color(0x2E9BFF), color(0x4A2FD8)], [0, 0.55, 1]),
                               startCenter: CGPoint(x: iris.x - 20, y: iris.y - 26), startRadius: 0,
                               endCenter: iris, endRadius: 92, options: [])
        ctx.setFillColor(color(0x140A5A, 0.9))
        ctx.fillEllipse(in: CGRect(x: iris.x - 34, y: iris.y - 34, width: 68, height: 68))
        ctx.restoreGState()
        // The glint.
        ctx.setFillColor(color(0xFFFFFF, 0.95))
        ctx.fillEllipse(in: CGRect(x: iris.x - 50, y: iris.y - 56, width: 32, height: 32))

        ctx.restoreGState()
    }
}
