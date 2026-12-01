// Draws Pane's app icon at 1024 × 1024: a window of four frosted glass panes, one of them lit, over a blue-to-violet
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

        // The window: four panes of frosted glass in two rows, one lit as if something shows through it.
        let lights: CGFloat = 250, gap: CGFloat = 14, radius: CGFloat = 40
        let span = lights * 2 + gap
        let origin = CGPoint(x: 512 - span / 2, y: 512 - span / 2)
        for row in 0..<2 {
            for col in 0..<2 {
                let rect = CGRect(x: origin.x + CGFloat(col) * (lights + gap), y: origin.y + CGFloat(row) * (lights + gap),
                                  width: lights, height: lights)
                let path = rounded(rect, radius)
                let lit = row == 0 && col == 1

                ctx.saveGState()
                ctx.setShadow(offset: CGSize(width: 0, height: 20), blur: 36, color: color(0x140A5A, 0.4))
                ctx.addPath(path)
                ctx.setFillColor(color(0xFFFFFF, 0.2))
                ctx.fillPath()
                ctx.restoreGState()

                ctx.saveGState()
                ctx.addPath(path)
                ctx.clip()
                if lit {
                    // The lit pane: bright glass, with the picture's glow in it.
                    ctx.drawLinearGradient(gradient([color(0xFFFFFF, 0.95), color(0xBFF6FF, 0.85)], [0, 1]),
                                           start: CGPoint(x: rect.midX, y: rect.minY), end: CGPoint(x: rect.midX, y: rect.maxY), options: [])
                    ctx.drawRadialGradient(gradient([color(0x6FE8FF, 0.9), color(0x6FE8FF, 0)], [0, 1]),
                                           startCenter: CGPoint(x: rect.midX, y: rect.midY + 20), startRadius: 0,
                                           endCenter: CGPoint(x: rect.midX, y: rect.midY + 20), endRadius: 150, options: [])
                } else {
                    ctx.drawLinearGradient(gradient([color(0xFFFFFF, 0.5), color(0xFFFFFF, 0.16), color(0xFFFFFF, 0.1)], [0, 0.5, 1]),
                                           start: CGPoint(x: rect.midX, y: rect.minY), end: CGPoint(x: rect.midX, y: rect.maxY), options: [])
                    // A sheen across its upper left corner.
                    ctx.move(to: CGPoint(x: rect.minX, y: rect.minY))
                    ctx.addLine(to: CGPoint(x: rect.minX + 150, y: rect.minY))
                    ctx.addLine(to: CGPoint(x: rect.minX, y: rect.minY + 120))
                    ctx.closePath()
                    ctx.setFillColor(color(0xFFFFFF, 0.2))
                    ctx.fillPath()
                }
                ctx.restoreGState()

                ctx.addPath(path)
                ctx.setStrokeColor(color(0xFFFFFF, lit ? 0.95 : 0.65))
                ctx.setLineWidth(5)
                ctx.strokePath()
            }
        }

        ctx.restoreGState()
    }
}
