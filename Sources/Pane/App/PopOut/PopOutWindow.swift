import AppKit
import SwiftUI
import StreamProtocol

/// One window of one saved Mac, to show alone in its own window (right-click its thumbnail in the
/// strip, Pop Out). A value, so the same window popped out twice brings the first one forward
/// (`PopOutLauncher`), and what a pop-out's process is started with (`PopOutLaunch`).
struct PopOutRequest: Codable, Hashable {
    /// The saved Mac (`StreamClient.macInfo`), which the new window dials as its own session.
    let macID: String
    let windowID: UInt32
    let appName: String
    let bundleID: String
    let title: String
    /// The Mac window's size in points, for the new window's first size.
    let width: Int
    let height: Int

    init(macID: String, window: WindowInfo) {
        self.macID = macID
        windowID = window.id
        appName = window.appName
        bundleID = window.bundleID
        title = window.title
        width = window.width
        height = window.height
    }
}

/// A window that shows one Mac window and nothing else: no sidebar, strip or toolbar, only the picture
/// and its input. It is a session of its own (as each Pane window is): it dials the same Mac,
/// picks its window at the first window list (`StreamClient.startSource`) and goes on as any session.
/// The Mac's menus for the app still show in this Mac's menu bar while it is the key window.
struct PopOutWindow: View {
    let request: PopOutRequest
    @StateObject private var client = StreamClient()
    @StateObject private var statsReporter = ClientStatsReporter()
    @State private var zoom = StreamZoomModel()
    @State private var panelSize: CGSize = .zero
    @State private var pendingViewport: Task<Void, Never>?
    @State private var sized = false
    /// The dial has started: from then on the client's own status line says how it is going.
    @State private var dialed = false

    /// How long a Mac on this network gets to be listed before the saved Mac is dialed at its saved
    /// addresses (the remote door) instead, and how long the row is watched for in all.
    private static let rowWait: Duration = .seconds(8)
    private static let giveUp: Duration = .seconds(60)

    var body: some View {
        ZStack {
            Color.black
            ZoomedStreamView(client: client, zoom: zoom)
            StreamInput(client: client, zoom: zoom)
            LockedMacShade(client: client)
            if let line = cover {
                VStack(spacing: 14) {
                    if loading { ProgressView().controlSize(.large) }
                    Text(line)
                        .foregroundStyle(.white.opacity(0.7))
                        .multilineTextAlignment(.center)
                }
                // Always on black: drawn for a dark background, whatever the Mac's appearance (in Light the
                // secondary grey and the spinner are dark, and vanish).
                .environment(\.colorScheme, .dark)
                .padding(24)
                .allowsHitTesting(false)
            }
        }
        .clipped()
        // The title bar is clear, as the main window's is: black behind it, the picture below it.
        .background(Color.black.ignoresSafeArea())
        .modifier(ClearTitleBar())
        .frame(minWidth: 240, minHeight: 160)
        .navigationTitle(title)
        .background(WindowAccessor { window in
            SessionRegistry.shared.attach(client, to: window)
            if let window, !sized { sized = true; size(window) }
        })
        .focusedSceneObject(client)
        .onGeometryChange(for: CGSize.self, of: { $0.size }) { panelSize = $0; sendViewport(after: 0.25) }
        .onChange(of: client.connected) { _, up in if up { sendViewport() } }
        // This process's Dock icon is Pane's, badged with the streamed app's.
        .onChange(of: client.icons[request.bundleID], initial: true) { _, icon in
            if let icon { NSApp.applicationIconImage = PopOutIcon.badged(with: icon) }
        }
        .onChange(of: client.active) { _, _ in zoom.reset(); sendViewport() }
        .task {
            statsReporter.attach(to: client)
            await dial()
        }
    }

    private var title: String {
        let mac = client.macName.isEmpty ? "Mac" : client.macName
        if let w = client.windows.first(where: { $0.id == request.windowID }) { return "\(w.appName) on \(mac)" }
        return "\(request.appName) on \(mac)"
    }

    /// What shows over the black while the window's picture is not there: the connection's own words
    /// until it is up, then a note if the Mac's window has gone.
    private var cover: String? {
        guard client.lockShade == nil else { return nil }
        let mac = client.macName.isEmpty ? client.displayName(request.macID) : client.macName
        // The client's idle status ("Looking for Macs on this network") says nothing of this window's
        // errand, so until the dial starts the words are ours; after it, the dial's own.
        if !client.connected { return dialed ? client.status : "Looking for \(mac)…" }
        let listed = client.windows.contains(where: { $0.id == request.windowID })
        if client.active == .window(request.windowID) {
            // Streaming: the cover stays until the first picture has been decoded.
            return client.videoSize == .zero ? "Starting \(request.appName) from \(mac)…" : nil
        }
        if !listed, client.active == .none { return "\(request.appName) has no window like this on \(mac) now." }
        return "Opening \(request.appName) on \(mac)…"
    }

    /// The cover's words are about something still coming (the connection, the window's first picture),
    /// not something gone.
    private var loading: Bool {
        !client.connected || client.active != .none || client.windows.contains(where: { $0.id == request.windowID })
    }

    /// Connects this session to the request's Mac: its row on this network the moment one is listed
    /// (a new process finds Macs slower than the app does, so it is given `rowWait`), else the saved
    /// Mac at its saved addresses (the remote door). The row is still watched for after that, until
    /// `giveUp`: a Mac at home is nearly always listed in the end, where its internet address is not
    /// the way in.
    private func dial() async {
        client.startSource = .window(request.windowID)
        client.startBrowsing()
        client.startRemote()
        let step = Duration.milliseconds(250)
        var waited = Duration.zero
        var remoteTried = false
        while waited < Self.giveUp {
            if client.connected || Task.isCancelled { return }
            if let row = client.macs.first(where: { $0.savedID == request.macID && $0.route != .remote }) {
                dialed = true
                client.connect(to: row)
                return
            }
            if waited >= Self.rowWait, !remoteTried {
                remoteTried = true
                dialed = true
                #if DEBUG
                print("popout: no row of \(request.macID) after \(Self.rowWait); rows: \(client.macs.map { "\($0.name) \($0.route) \($0.savedID ?? "-")" })")
                #endif
                if let row = client.macs.first(where: { $0.savedID == request.macID }) {
                    client.connect(to: row)
                } else {
                    client.dialSaved(request.macID, why: .tap)
                }
            }
            try? await Task.sleep(for: step)
            waited += step
        }
    }

    /// The window's first size: the Mac window's own, kept inside the screen, plus the title bar.
    private func size(_ window: NSWindow) {
        guard request.width > 0, request.height > 0,
              let room = (window.screen ?? NSScreen.main)?.visibleFrame.size else { return }
        let fit = min(1, (room.width - 80) / CGFloat(request.width), (room.height - 120) / CGFloat(request.height))
        // The picture sits under the title bar's safe area, so the window is that much taller than it.
        let bar = max(0, (window.contentView?.frame.height ?? 0) - window.contentLayoutRect.height)
        window.setContentSize(NSSize(width: max(240, CGFloat(request.width) * fit),
                                     height: max(160, CGFloat(request.height) * fit) + bar))
        window.center()
    }

    /// Tells the host the picture's size, now or after `delay`; a newer call replaces a pending one, so
    /// a live resize sends only where it settles (StreamScreen.sendViewport).
    private func sendViewport(after delay: Double = 0) {
        pendingViewport?.cancel()
        pendingViewport = Task { @MainActor in
            if delay > 0 {
                try? await Task.sleep(for: .seconds(delay))
                if Task.isCancelled { return }
            }
            guard client.connected, panelSize.width > 0, panelSize.height > 0 else { return }
            let fps = StreamClient.wantedFPS(remote: client.awayCapsFrameRate)
            client.sendViewport(Viewport(width: Double(panelSize.width), height: Double(panelSize.height),
                                         scale: nil, fps: fps))
        }
    }
}
