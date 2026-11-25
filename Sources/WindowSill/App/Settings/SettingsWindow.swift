import AppKit
import SwiftUI

/// Window Sill's Settings window: the Settings panel (HostSettingsPanel) for the session whose window
/// was used last (SessionRegistry.current), or why there is nothing to set. Each window is its own
/// session, so the title names the Mac.
struct SettingsWindow: View {
    @ObservedObject private var registry = SessionRegistry.shared

    var body: some View {
        Group {
            if let client = registry.current.client {
                SessionSettings(client: client)
            } else {
                notConnected
            }
        }
        .frame(minWidth: 420, idealWidth: 460, minHeight: 520, idealHeight: 700)
    }

    private var notConnected: some View {
        NotConnected(title: "No Mac Connected",
                     detail: "Connect to a Mac in a Window Sill window to change its settings here.")
    }
}

private struct SessionSettings: View {
    @ObservedObject var client: StreamClient

    var body: some View {
        if client.connected {
            HostSettingsPanel(client: client,
                              close: { NSApp.keyWindow?.performClose(nil) },
                              showsDone: false,
                              pairThisDevice: {
                                  NSApp.keyWindow?.performClose(nil)
                                  NotificationCenter.default.post(name: SettingsWindow.pairThisMac, object: client)
                              })
                .navigationTitle(client.macName.isEmpty ? "Settings" : "\(client.macName) Settings")
        } else {
            NotConnected(title: "Not Connected",
                         detail: "Connect to a Mac in this session's window to change its settings here.")
                .navigationTitle("Settings")
        }
    }
}

extension SettingsWindow {
    /// Pair This Mac… in the Settings window: the session window (the notification's object is its
    /// client) shows its pairing sheet.
    static let pairThisMac = Notification.Name("WindowSill.pairThisMac")
}

/// No host to set: why, and this Mac's own Appearance, which needs none.
private struct NotConnected: View {
    let title: String
    let detail: String

    var body: some View {
        VStack(spacing: 0) {
            Form { AppearanceSection() }
                .formStyle(.grouped)
                .frame(height: 120)
                .scrollDisabled(true)
            ContentUnavailableView(title, systemImage: "desktopcomputer", description: Text(detail))
        }
    }
}
