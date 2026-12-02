import AppKit
import SwiftUI
import StreamProtocol

/// One window of one saved Mac, to show alone in its own window (right-click its thumbnail in the
/// strip, Pop Out). A value, so it is the window's identity: the same window popped out twice brings
/// the first one forward.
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
    /// An app with no window yet: the new window asks the Mac to launch it (`windowID` is 0) and shows
    /// the window the Mac picks for it.
    var launch = false

    /// An app to open in its own window when it has none running.
    init(macID: String, launching app: SidebarApp) {
        self.macID = macID
        windowID = 0
        appName = app.name
        bundleID = app.bundleID
        title = ""
        width = 0
        height = 0
        launch = true
    }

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

/// The row a session reached its Mac by, handed to the pop-out opened from it, so the new session
/// dials at once instead of waiting to discover the Mac again. In memory only (a row holds a
/// Bonjour endpoint, which a `PopOutRequest` cannot carry), taken once by the window it was left
/// for: a window restored at launch has none and discovers as before.
@MainActor
enum PopOutRows {
    private static var rows: [String: FoundMac] = [:]

    /// Leaves the row `client` can see for `macID` (a network or Direct one, not the remote door).
    static func leave(from client: StreamClient, for macID: String) {
        if let row = client.macs.first(where: { $0.savedID == macID && $0.route != .remote }) { rows[macID] = row }
    }

    static func take(_ macID: String) -> FoundMac? { rows.removeValue(forKey: macID) }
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
    /// The colour of the app's interface, read from its window's thumbnail (`EdgeColor`).
    @State private var tone: Color?

    /// How long a Mac on this network gets to be listed before the saved Mac is dialed at its saved
    /// addresses (the remote door) instead, and how long the row is watched for in all.
    private static let rowWait: Duration = .seconds(8)
    private static let giveUp: Duration = .seconds(60)

    var body: some View {
        ZStack {
            backing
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
        .background(backing.ignoresSafeArea())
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
        .onChange(of: client.targetThumbnail(targetID), initial: true) { _, image in
            if let image, let color = EdgeColor.of(image) { tone = color }
        }
        .onChange(of: client.active) { _, _ in zoom.reset(); sendViewport() }
        .task {
            statsReporter.attach(to: client)
            await dial()
        }
    }

    /// The app's own colour once its picture is up (what shows around the picture and behind the title
    /// bar), else black.
    private var backing: Color {
        guard client.videoSize != .zero, let tone else { return .black }
        return tone
    }

    private var title: String {
        let mac = client.macName.isEmpty ? "Mac" : client.macName
        if let id = targetID, let w = client.windows.first(where: { $0.id == id }) { return "\(w.appName) on \(mac)" }
        return "\(request.appName) on \(mac)"
    }

    /// The Mac window this one shows: the request's, or for a launched app the window the Mac picked
    /// for it, once it is the one streaming.
    private var targetID: UInt32? {
        if !request.launch { return request.windowID }
        if case .window(let id) = client.active,
           client.windows.first(where: { $0.id == id })?.bundleID == request.bundleID { return id }
        return nil
    }

    /// What shows over the black while the window's picture is not there: the connection's own words
    /// until it is up, then a note if the Mac's window has gone.
    private var cover: String? {
        guard client.lockShade == nil else { return nil }
        let mac = client.macName.isEmpty ? client.displayName(request.macID) : client.macName
        // The client's idle status ("Looking for Macs on this network") says nothing of this window's
        // errand, so until the dial starts the words are ours; after it, the dial's own.
        if !client.connected { return dialed ? client.status : "Looking for \(mac)…" }
        if request.launch, targetID == nil { return "Opening \(request.appName) on \(mac)…" }
        let id = targetID ?? request.windowID
        let listed = client.windows.contains(where: { $0.id == id })
        if client.active == .window(id) {
            // Streaming: the cover stays until the first picture has been decoded.
            return client.videoSize == .zero ? "Starting \(request.appName) from \(mac)…" : nil
        }
        if !listed, client.active == .none { return "\(request.appName) has no window like this on \(mac) now." }
        return "Opening \(request.appName) on \(mac)…"
    }

    /// The cover's words are about something still coming (the connection, the window's first picture),
    /// not something gone.
    private var loading: Bool {
        request.launch || !client.connected || client.active != .none
            || client.windows.contains(where: { $0.id == request.windowID })
    }

    /// Connects this session to the request's Mac: its row on this network the moment one is listed
    /// (a new session finds Macs a little after the window opens, so it is given `rowWait`), else the saved
    /// Mac at its saved addresses (the remote door). The row is still watched for after that, until
    /// `giveUp`: a Mac at home is nearly always listed in the end, where its internet address is not
    /// the way in.
    private func dial() async {
        await connect()
        guard request.launch, !Task.isCancelled else { return }
        // Once the Mac is up and has said what it streams, ask it to open the app: it picks the app's
        // window itself, and that becomes this window's picture.
        var waited = Duration.zero
        while client.active == .none, waited < .seconds(15), !Task.isCancelled {
            try? await Task.sleep(for: .milliseconds(250))
            waited += .milliseconds(250)
        }
        if client.connected { client.launch(bundleID: request.bundleID) }
    }

    private func connect() async {
        if !request.launch { client.startSource = .window(request.windowID) }
        client.startBrowsing()
        client.startRemote()
        let step = Duration.milliseconds(250)
        var waited = Duration.zero
        var remoteTried = false
        // The session this window was opened from knew the Mac's row: dial it now, and give it the
        // discovery wait to come up before the loop below looks for rows itself.
        if let hinted = PopOutRows.take(request.macID) {
            dialed = true
            client.connect(to: hinted)
            while waited < Self.rowWait, !client.connected, !Task.isCancelled {
                try? await Task.sleep(for: step)
                waited += step
            }
        }
        while waited < Self.giveUp {
            if Task.isCancelled { return }
            if client.connected { return }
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

extension StreamClient {
    /// The strip's picture of one window, once the Mac has sent it.
    func targetThumbnail(_ id: UInt32?) -> NSImage? { id.flatMap { thumbnails[$0] } }
}

/// The colour of a window's interface, for the space around its picture: the thumbnail is shrunk to a
/// small grid, the dark frame the Mac puts round a window (the shadow, which streams as black) is
/// found and skipped, and the colour just inside it is averaged.
enum EdgeColor {
    static func of(_ image: NSImage) -> Color? {
        guard let cg = image.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return nil }
        let n = 48
        var px = [UInt8](repeating: 0, count: n * n * 4)
        let drew = px.withUnsafeMutableBytes { buf -> Bool in
            guard let ctx = CGContext(data: buf.baseAddress, width: n, height: n, bitsPerComponent: 8, bytesPerRow: n * 4,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return false }
            ctx.interpolationQuality = .low
            ctx.draw(cg, in: CGRect(x: 0, y: 0, width: n, height: n))
            return true
        }
        guard drew else { return nil }
        func rgb(_ x: Int, _ y: Int) -> (Int, Int, Int, Int) {
            let i = (y * n + x) * 4
            return (Int(px[i]), Int(px[i + 1]), Int(px[i + 2]), Int(px[i + 3]))
        }
        func dark(_ x: Int, _ y: Int) -> Bool {
            let c = rgb(x, y)
            return c.3 < 40 || (c.0 + c.1 + c.2) < 36
        }
        var minX = n, minY = n, maxX = -1, maxY = -1
        for y in 0..<n { for x in 0..<n where !dark(x, y) {
            minX = min(minX, x); maxX = max(maxX, x); minY = min(minY, y); maxY = max(maxY, y)
        } }
        guard maxX - minX > 8, maxY - minY > 8 else { return nil }
        // A ring a few cells inside the content's box, away from rounded corners.
        let inset = 3
        var r = 0, g = 0, b = 0, count = 0
        func add(_ x: Int, _ y: Int) {
            guard x >= 0, y >= 0, x < n, y < n, !dark(x, y) else { return }
            let c = rgb(x, y); r += c.0; g += c.1; b += c.2; count += 1
        }
        let midX = (minX + maxX) / 2, midY = (minY + maxY) / 2
        for d in -6...6 {
            add(midX + d, minY + inset); add(midX + d, maxY - inset)
            add(minX + inset, midY + d); add(maxX - inset, midY + d)
        }
        guard count > 0 else { return nil }
        return Color(red: Double(r / count) / 255, green: Double(g / count) / 255, blue: Double(b / count) / 255)
    }
}
