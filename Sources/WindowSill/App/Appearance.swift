import AppKit
import SwiftUI

/// Light, dark, or the system's choice, for every Window Sill window at once (Settings › Appearance).
/// Applied as the app's appearance, so windows, sheets, menus and the Settings window all follow it.
enum AppAppearance: String, CaseIterable, Identifiable {
    case auto, light, dark

    static let key = "WindowSill.appearance"

    var id: String { rawValue }

    var title: String {
        switch self {
        case .auto: return "Auto"
        case .light: return "Light"
        case .dark: return "Dark"
        }
    }

    static var current: AppAppearance {
        UserDefaults.standard.string(forKey: key).flatMap(AppAppearance.init(rawValue:)) ?? .auto
    }

    /// Makes the app follow `self` (nil: the system's Light or Dark). Main thread.
    func apply() {
        switch self {
        case .auto: NSApp.appearance = nil
        case .light: NSApp.appearance = NSAppearance(named: .aqua)
        case .dark: NSApp.appearance = NSAppearance(named: .darkAqua)
        }
    }
}

extension Color {
    /// One colour for Light and another for Dark, resolved by the appearance it is drawn in.
    static func adaptive(light: UInt32, dark: UInt32) -> Color {
        Color(nsColor: NSColor(name: nil) { appearance in
            let isDark = appearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
            return NSColor(rgb: isDark ? dark : light)
        })
    }
}

private extension NSColor {
    convenience init(rgb: UInt32) {
        self.init(srgbRed: CGFloat((rgb >> 16) & 0xFF) / 255, green: CGFloat((rgb >> 8) & 0xFF) / 255,
                  blue: CGFloat(rgb & 0xFF) / 255, alpha: 1)
    }
}

/// Settings › Appearance: Auto, Light or Dark, for every window at once. Not sent to the host.
struct AppearanceSection: View {
    @AppStorage(AppAppearance.key) private var appearance = AppAppearance.auto

    var body: some View {
        Section {
            Picker("Appearance", selection: $appearance) {
                ForEach(AppAppearance.allCases) { Text($0.title).tag($0) }
            }
            .pickerStyle(.segmented)
        } footer: {
            Text("Auto follows this Mac's Light or Dark setting.")
                .font(.footnote)
                .foregroundStyle(.secondary)
        }
        .onChange(of: appearance, initial: false) { _, new in new.apply() }
    }
}
