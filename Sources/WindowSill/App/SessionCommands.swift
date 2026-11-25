import AppKit
import SwiftUI
import StreamProtocol

/// Window Sill's own menus. Everything the iOS bar's buttons and gestures do is here too, with keyboard
/// shortcuts that hold ⌃⌥⌘ so they stay Window Sill's while ⌘ shortcuts go to the streamed Mac
/// (StreamInputView.performKeyEquivalent).
struct SessionCommands: Commands {
    @FocusedObject private var client: StreamClient?
    @FocusedValue(\.streamScreen) private var screen
    @AppStorage(StreamInputView.sendShortcutsKey) private var sendShortcuts = true

    private var connected: Bool { client?.connected == true }

    var body: some Commands {
        CommandGroup(after: .newItem) {
            Divider()
            Button("Disconnect") { client?.disconnect() }
                .keyboardShortcut("w", modifiers: [.control, .option, .command])
                .disabled(!connected)
        }

        CommandMenu("Stream") {
            Button(screen?.sidebarShown == true ? "Hide Sidebar" : "Show Sidebar") { screen?.toggleSidebar() }
                .keyboardShortcut("s", modifiers: [.control, .option, .command])
                .disabled(!connected)
            Button("Apps…") { screen?.columns = .all }
                .keyboardShortcut("a", modifiers: [.control, .option, .command])
                .disabled(!connected)
            Button(client?.desktopButton.label ?? "Desktop") { client?.tapDesktop() }
                .keyboardShortcut("d", modifiers: [.control, .option, .command])
                .disabled(!connected)
            Button("Next Window") { step(1) }
                .keyboardShortcut("]", modifiers: [.control, .option, .command])
                .disabled(!connected)
            Button("Previous Window") { step(-1) }
                .keyboardShortcut("[", modifiers: [.control, .option, .command])
                .disabled(!connected)
            Divider()
            Menu("Text Size") {
                if let client, let screen {
                    let offered = client.textScaleOffersOff
                    ForEach(TextScale.detents(offered: offered), id: \.self) { d in
                        Button(TextScale.title(at: d)) { screen.textScale = TextScale.scale(at: d) }
                    }
                }
            }
            .disabled(!(client?.textScaleSelectable ?? false))
            Button("Larger Text") { stepScale(up: true) }
                .keyboardShortcut("=", modifiers: [.control, .option, .command])
                .disabled(!(client?.textScaleSelectable ?? false))
            Button("Smaller Text") { stepScale(up: false) }
                .keyboardShortcut("-", modifiers: [.control, .option, .command])
                .disabled(!(client?.textScaleSelectable ?? false))
            Divider()
            Button("Pair This Mac…") { screen?.pairingOverlay = true }.disabled(!connected)
            Button("Take the Tour") { screen?.tourShown = true }.disabled(!connected)
        }

        CommandMenu("Mac") {
            Section("Keys") {
                Button("Spotlight") { KeyChord.spotlight.forEach { client?.sendInput($0) } }
                    .keyboardShortcut(.space, modifiers: [.control, .option, .command])
                Button("App Switcher (⌘Tab)") { KeyChord.press(0x2B, with: .command).forEach { client?.sendInput($0) } }
                    .keyboardShortcut(.tab, modifiers: [.control, .option, .command])
                Button("Force Quit… (⌥⌘Esc)") { KeyChord.press(0x29, with: [.option, .command]).forEach { client?.sendInput($0) } }
                Button("Lock Screen (⌃⌘Q)") { KeyChord.press(0x14, with: [.control, .command]).forEach { client?.sendInput($0) } }
            }
            .disabled(!connected)
            Section("Trackpad Gestures") {
                gesture("Mission Control", .swipeUp, key: .upArrow)
                gesture("App Exposé", .swipeDown, key: .downArrow)
                gesture("Previous Space", .swipeRight, key: .leftArrow)
                gesture("Next Space", .swipeLeft, key: .rightArrow)
                gesture("Show Desktop", .spread, key: nil)
                gesture("Apps", .pinch, key: nil)
            }
            .disabled(!connected || (client?.hostGestures ?? 0) < 1)
            Divider()
            Toggle("Send ⌘ Shortcuts to Mac", isOn: $sendShortcuts)
        }

        CommandGroup(after: .toolbar) {
            Button((screen?.barShown ?? true) ? "Hide Bar" : "Show Bar") { screen?.barShown.toggle() }
                .keyboardShortcut("b", modifiers: [.control, .option, .command])
                .disabled(screen == nil)
            Button("Zoom In") { zoom(by: 1.5) }
                .keyboardShortcut("=", modifiers: [.option, .command, .shift])
                .disabled(screen == nil)
            Button("Zoom Out") { zoom(by: 1 / 1.5) }
                .keyboardShortcut("-", modifiers: [.option, .command, .shift])
                .disabled(screen == nil)
            Button("Actual Size") { screen?.zoom.reset() }
                .keyboardShortcut("0", modifiers: [.option, .command, .shift])
                .disabled(screen == nil)
            Button("Float on Top") { toggleFloat() }
                .keyboardShortcut("t", modifiers: [.control, .option, .command])
            Divider()
        }
    }

    private func gesture(_ title: String, _ g: TrackpadGestures.Gesture, key: KeyEquivalent?) -> some View {
        Group {
            if let key {
                Button(title) { _ = client?.sendGesture(g, fingers: 3) }.keyboardShortcut(key, modifiers: [.control, .option, .command])
            } else {
                Button(title) { _ = client?.sendGesture(g, fingers: 3) }
            }
        }
    }

    private func step(_ by: Int) {
        guard let client else { return }
        let windows = client.orderedWindows
        guard !windows.isEmpty else { return }
        var i = 0
        if case .window(let id) = client.active, let at = windows.firstIndex(where: { $0.id == id }) {
            i = (at + by + windows.count) % windows.count
        }
        client.select(.window(windows[i].id))
    }

    private func stepScale(up: Bool) {
        guard let client, let screen else { return }
        let offered = client.textScaleOffersOff
        let position = TextScale.position(of: screen.textScale, offered: offered)
        screen.textScale = TextScale.scale(at: TextScale.step(from: position, up: up, offered: offered))
    }

    private func zoom(by factor: CGFloat) {
        guard let screen, screen.paneSize.width > 0 else { return }
        var z = screen.zoom.zoom
        let size = screen.paneSize
        let mid = CGPoint(x: size.width / 2, y: size.height / 2)
        z.pinch(factor: factor, from: mid, to: mid, in: size)
        z.settle()
        screen.zoom.set(z)
    }

    /// Keeps the key window above every other app's, the Mac's stand-in for iOS's Picture in Picture.
    private func toggleFloat() {
        guard let window = NSApp.keyWindow else { return }
        window.level = window.level == .floating ? .normal : .floating
        window.collectionBehavior.formUnion(window.level == .floating ? [.canJoinAllSpaces, .fullScreenAuxiliary] : [])
    }
}
