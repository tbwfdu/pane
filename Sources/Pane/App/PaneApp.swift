import AppKit
import SwiftUI
import StreamProtocol

/// Pane: Sill's client, as a Mac app. Each window is its own session with its own StreamClient,
/// as each window of Sill on iPad is: two windows can show two Macs, or two windows of one Mac.
@main
struct PaneApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var appDelegate

    var body: some Scene {
        WindowGroup("Pane", id: "session") {
            SessionWindow()
        }
        .defaultSize(width: 1280, height: 860)
        .windowToolbarStyle(.unified)
        .commands { SessionCommands() }

        // A Mac window shown alone (right-click its thumbnail or an app: Pop Out). The request is the
        // window's value, so the same one opened twice brings the first forward.
        WindowGroup("Pane", id: "popout", for: PopOutRequest.self) { $request in
            if let request { PopOutWindow(request: request) }
        }
        .defaultSize(width: 900, height: 640)
        .windowToolbarStyle(.unified)

        // The host's settings and this Mac's own, for the session used last (⌘, or the toolbar).
        Settings {
            SettingsWindow()
        }
        .windowResizability(.contentMinSize)
    }
}

/// In full screen the toolbar hides, and shows with the window's buttons (the way out) when the pointer
/// reaches the top of the screen. Before macOS 15 it stays shown.
struct ToolbarOnHoverInFullScreen: ViewModifier {
    func body(content: Content) -> some View {
        if #available(macOS 15, *) {
            content.windowToolbarFullScreenVisibility(.onHover)
        } else {
            content
        }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        // Run as a regular app even when launched as a bare SwiftPM binary (no bundle).
        NSApp.setActivationPolicy(.regular)
        NSApp.activate(ignoringOtherApps: true)
        NSWindow.allowsAutomaticWindowTabbing = false
        AppAppearance.current.apply()
        RemoteMenuBar.shared.start()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    /// sill://pair links (a pairing link a Mac shows, opened from Messages or a browser).
    func application(_ application: NSApplication, open urls: [URL]) {
        for url in urls { SessionRegistry.shared.focused?.handleOpenURL(url) }
    }
}

/// One window: its own client, the connect screen until a session is up, then the stream screen.
struct SessionWindow: View {
    @StateObject private var client = StreamClient()
    @StateObject private var statsReporter = ClientStatsReporter()

    var body: some View {
        Group {
            if client.connected {
                StreamScreen(client: client)
            } else {
                // The connect screen runs up under a clear title bar.
                ConnectScreen(client: client)
                    .background(Palette.backdrop)
                    .ignoresSafeArea(edges: .top)
                    .modifier(ClearTitleBar())
            }
        }
        .frame(minWidth: 640, minHeight: 420)
        .background(WindowAccessor { window in SessionRegistry.shared.attach(client, to: window) })
        .focusedSceneObject(client)
        .onAppear {
            statsReporter.attach(to: client)
            client.startBrowsing()
            client.startRemote()
        }
        .onOpenURL { client.handleOpenURL($0) }
    }
}

/// Which window shows which session: the menu bar's Mac menus and the display-sleep hold read it.
final class SessionRegistry: ObservableObject {
    static let shared = SessionRegistry()
    private struct Entry { weak var client: StreamClient?; weak var window: NSWindow? }
    private var entries: [Entry] = []

    /// The session whose window was key last: the one the Settings window shows. Held weakly, so a
    /// closed window's session still goes away.
    struct Current { weak var client: StreamClient? }
    @Published private(set) var current = Current()
    private var keyObserver: NSObjectProtocol?

    private init() {
        keyObserver = NotificationCenter.default.addObserver(forName: NSWindow.didBecomeKeyNotification, object: nil,
                                                             queue: .main) { [weak self] note in
            guard let self, let client = self.client(for: note.object as? NSWindow) else { return }
            if self.current.client !== client { self.current = Current(client: client) }
        }
    }

    func attach(_ client: StreamClient, to window: NSWindow?) {
        entries.removeAll { $0.client == nil || $0.window == nil || $0.client === client }
        entries.append(Entry(client: client, window: window))
        if current.client == nil || window?.isKeyWindow == true { current = Current(client: client) }
        DeviceIdleTimer.shared.session(client, window: window)
        RemoteMenuBar.shared.rebuild()
    }

    func client(for window: NSWindow?) -> StreamClient? {
        guard let window else { return nil }
        return entries.first { $0.window === window }?.client
    }

    /// The key window's session, else the main window's, else any.
    var focused: StreamClient? {
        client(for: NSApp.keyWindow) ?? client(for: NSApp.mainWindow) ?? entries.compactMap(\.client).first
    }
}

/// Hands the hosting NSWindow to a closure once the view is in one, and again if it moves.
struct WindowAccessor: NSViewRepresentable {
    let onWindow: (NSWindow?) -> Void

    func makeNSView(context: Context) -> NSView { Probe(onWindow: onWindow) }
    func updateNSView(_ nsView: NSView, context: Context) {}

    private final class Probe: NSView {
        let onWindow: (NSWindow?) -> Void
        init(onWindow: @escaping (NSWindow?) -> Void) { self.onWindow = onWindow; super.init(frame: .zero) }
        required init?(coder: NSCoder) { fatalError() }
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            let window = self.window
            DispatchQueue.main.async { [onWindow] in onWindow(window) }
        }
    }
}

/// No title text and no toolbar backing: the window's content shows through where the title bar is.
struct ClearTitleBar: ViewModifier {
    func body(content: Content) -> some View {
        if #available(macOS 15, *) {
            content
                .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
                .toolbar(removing: .title)
        } else {
            content
        }
    }
}
