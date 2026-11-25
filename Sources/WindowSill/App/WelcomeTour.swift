import SwiftUI

/// A short tour of Window Sill's controls, the first time a Mac's picture shows and again after an
/// update that adds controls (Stream › Take the Tour shows it any time). The Mac's counterpart of the
/// iOS client's card tour (TourPolicy, TourOverlay upstream), written for a mouse and a keyboard.
struct WelcomeTour: View {
    @ObservedObject var client: StreamClient
    let close: () -> Void

    /// Raise when a release adds controls worth showing again.
    static let version = 1
    static let key = "WindowSill.tourSeen"
    static var owed: Bool { UserDefaults.standard.integer(forKey: key) < version }

    private var mac: String { client.macName.isEmpty ? "your Mac" : client.macName }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Using \(mac) from this Mac").font(.title2.weight(.semibold))
            row("rectangle.on.rectangle", "Pick a window", "Click a thumbnail in the bar. Hover one for its Close, Minimize and Full Screen buttons; drag to reorder.")
            row("magnifyingglass", "Apps", "Search the Mac's apps and open any of them (⌃⌥⌘A).")
            row("desktopcomputer", "Desktop", "Shows the whole screen. With more than one display, click again for the next (⌃⌥⌘D).")
            row("textformat.size", "Aa", "Sets the text size: the Mac resizes the window so its text shows at that size here.")
            row("cursorarrow.click.2", "Mouse and keyboard", "Click, scroll and type in the picture as on the Mac itself. ⌘ shortcuts go to the Mac; ⌃⌥⌘ shortcuts stay Window Sill's.")
            row("hand.pinch", "Zoom", "Pinch on the trackpad to zoom the picture; double-tap with two fingers to go back.")
            row("filemenu.and.selection", "Menus", "The streamed app's menus are in the menu bar, under its name, and behind Menus in the bar.")
            row("doc.on.clipboard", "Clipboard", "Text copied on the Mac is ready to paste here. Copy here and click Paste to send it there.")
            row("macwindow.on.rectangle", "Mac › Gestures and keys", "Mission Control, Spaces, Spotlight and the app switcher, which this Mac keeps for itself.")
            HStack {
                Spacer()
                Button("Done") { finish() }.keyboardShortcut(.defaultAction).controlSize(.large)
            }
        }
        .padding(24)
        .frame(width: 520)
    }

    private func row(_ symbol: String, _ title: String, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: symbol).font(.title3).frame(width: 28).foregroundStyle(Palette.accent)
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.headline)
                Text(text).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func finish() {
        UserDefaults.standard.set(Self.version, forKey: Self.key)
        close()
    }
}
