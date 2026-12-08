import AppKit
import SwiftUI
import StreamProtocol

// The stream screen on a Mac. Ported from Sill's iOS client (StreamScreen.swift, Apache 2.0) with
// macOS changes: a sidebar of windows and apps (AppSidebar), the bar's buttons in the window's toolbar,
// the window strip under it, the Settings panel as an inspector, Aa as a menu, the window strip's traffic lights on hover, and
// native mouse and keyboard input (StreamInputView) in place of touch, the Pencil and the key row.

/// The app's own colours, each with a Light and a Dark value (Settings › Appearance).
enum Palette {
    static let bar = Color.adaptive(light: 0xF2F3F5, dark: 0x16181C)
    static let control = Color.adaptive(light: 0xE4E6EA, dark: 0x23262C)
    static let accent = Color.adaptive(light: 0x2F5BD3, dark: 0x9BB7FF)
    static let text = Color.adaptive(light: 0x1D1F23, dark: 0xEEF0F3)
    static let barLabel = Color.adaptive(light: 0x4B5058, dark: 0xC4C9D1)
    static let muted = Color.adaptive(light: 0x6B717B, dark: 0xA4ABB5)
    static let panel = Color.adaptive(light: 0xF5F6F8, dark: 0x1F2126)
    static let thumbBody = Color.adaptive(light: 0xDCDFE4, dark: 0x26282D)
    static let thumbTitleBar = Color.adaptive(light: 0xC9CDD3, dark: 0x34373D)
    static let iconFallback = Color.adaptive(light: 0xB4B9C1, dark: 0x3A3D44)
    /// Behind the strip and the toolbar: the picture's black in Dark, the window's own background in Light.
    static let backdrop = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua ? .black : .windowBackgroundColor
    })
    /// A card over everything else (the pairing card).
    static let card = Color.adaptive(light: 0xFFFFFF, dark: 0x1C1D20)
}

/// What a stream window's menu commands act on (SessionCommands, through `\.streamScreen`): the screen's
/// own state, published for the focused window.
@Observable @MainActor
final class StreamScreenModel {
    var barShown = true
    var pairingOverlay = false
    var textScale: Double? = nil
    var tourShown = false
    /// The sidebar (AppSidebar): shown unless hidden.
    var columns = NavigationSplitViewVisibility.all
    /// The window is in full screen: the stream alone fills it.
    var fullScreen = false
    /// Bumped to hand the keyboard back to the picture after a pick in the sidebar.
    var focusPicture = 0
    /// The Desktop tile's picture: a still of the Desktop's own stream, taken while it shows (the host
    /// sends thumbnails of windows only).
    var desktopPicture: NSImage?
    /// The picture's pane, for View › Zoom's middle.
    @ObservationIgnored var paneSize: CGSize = .zero
    @ObservationIgnored let zoom = StreamZoomModel()
    /// A Desktop row picked in the sidebar on a Mac with several displays: the display to step to, and
    /// the steps left (the host only steps to the next one, kind 47).
    @ObservationIgnored private var desktopTarget: (n: Int, stepsLeft: Int)?

    @ObservationIgnored private var columnsBeforeFullScreen: NavigationSplitViewVisibility?

    var sidebarShown: Bool { columns != .detailOnly }

    /// Full screen is the stream alone: the sidebar and the strip go (the toolbar hides by itself and
    /// comes back with the window's buttons when the pointer reaches the top), and come back after.
    func enterFullScreen() {
        guard !fullScreen else { return }
        columnsBeforeFullScreen = columns
        columns = .detailOnly
        fullScreen = true
    }

    func exitFullScreen() {
        guard fullScreen else { return }
        fullScreen = false
        if let before = columnsBeforeFullScreen { columns = before }
        columnsBeforeFullScreen = nil
    }

    func toggleSidebar() { columns = sidebarShown ? .detailOnly : .all }

    func pickDesktop(_ n: Int, client: StreamClient) {
        let count = client.hostDesktopDisplays ?? 1
        guard count > 1 else { desktopTarget = nil; client.select(.desktop); return }
        desktopTarget = (n, count)
        if client.active != .desktop { client.select(.desktop) } else { stepTowardDesktop(client) }
    }

    /// One step toward the picked display, each time the Mac's list says where the Desktop is.
    func stepTowardDesktop(_ client: StreamClient) {
        guard let target = desktopTarget, client.active == .desktop else { return }
        guard client.hostDesktopDisplay != target.n, target.stepsLeft > 0 else { desktopTarget = nil; return }
        desktopTarget = (target.n, target.stepsLeft - 1)
        client.tapDesktop()
    }
}

private struct StreamScreenKey: FocusedValueKey { typealias Value = StreamScreenModel }

extension FocusedValues {
    var streamScreen: StreamScreenModel? {
        get { self[StreamScreenKey.self] }
        set { self[StreamScreenKey.self] = newValue }
    }
}

struct StreamScreen: View {
    @ObservedObject var client: StreamClient
    @State private var model = StreamScreenModel()
    @State private var panelSize: CGSize = .zero
    @State private var pendingViewport: Task<Void, Never>? = nil
    @State private var linkLine = LinkLine()
    @State private var linkLineCheck: Task<Void, Never>? = nil
    /// This screen's window, to tell its full screen from another session window's.
    @State private var hostWindow: NSWindow?

    var body: some View {
        NavigationSplitView(columnVisibility: $model.columns) {
            AppSidebar(client: client, model: model)
                .navigationSplitViewColumnWidth(min: 220, ideal: 270, max: 360)
        } detail: {
            VStack(spacing: 0) {
                if model.barShown, !model.fullScreen {
                    // The streamed app's button at the row's right end, on its bottom edge: right above
                    // the window it acts on.
                    HStack(alignment: .bottom, spacing: 12) {
                        WindowStrip(client: client, desktopPicture: model.desktopPicture)
                        if case .window(let id) = client.active, client.lockShade == nil,
                           let window = client.windows.first(where: { $0.id == id }) {
                            StreamAppButton(client: client, window: window, scale: $model.textScale)
                                .padding(.bottom, 8)
                                .transition(.opacity)
                        }
                    }
                    .frame(height: 76)
                    .padding(.horizontal, 10)
                    .padding(.bottom, 4)
                    .transition(.move(edge: .top).combined(with: .opacity))
                }
                picture
            }
            .animation(.easeOut(duration: 0.18), value: model.barShown)
            // One quiet band: the toolbar and the strip on the picture's own black (the window's background
            // in Light), the toolbar's glass buttons over it, nothing of the desktop showing through.
            .background(Palette.backdrop.ignoresSafeArea())
            .modifier(ClearToolbarBackground())
        }
        .sheet(isPresented: $model.pairingOverlay) {
            PairingOverlay(client: client, close: { model.pairingOverlay = false })
                .frame(minWidth: 460, minHeight: 420)
        }
        .sheet(isPresented: $model.tourShown) {
            WelcomeTour(client: client) { model.tourShown = false }
        }
        .focusedSceneValue(\.streamScreen, model)
        .modifier(ToolbarOnHoverInFullScreen())
        .background(WindowAccessor { window in
            hostWindow = window
            if window?.styleMask.contains(.fullScreen) == true { model.enterFullScreen() } else { model.exitFullScreen() }
        })
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.willEnterFullScreenNotification)) { note in
            if note.object as? NSWindow === hostWindow { withAnimation(.easeOut(duration: 0.2)) { model.enterFullScreen() } }
        }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.willExitFullScreenNotification)) { note in
            if note.object as? NSWindow === hostWindow { withAnimation(.easeOut(duration: 0.2)) { model.exitFullScreen() } }
        }
        .navigationTitle(windowTitle)
        .onAppear {
            sendViewport()
            if client.pendingLink != nil { openPairingOverlay() }
            if WelcomeTour.owed { DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { if client.connected { model.tourShown = true } } }
        }
        .onChange(of: client.pendingLink) { _, link in if link != nil { openPairingOverlay() } }
        .task(id: client.active == .desktop) { await keepDesktopPicture() }
        .onChange(of: client.active) { _, _ in
            model.stepTowardDesktop(client)
            model.zoom.reset()
            sendViewport()
        }
        .onChange(of: client.connected) { _, up in if up { sendViewport() } }
        .onChange(of: panelSize) { _, _ in sendViewport(after: 0.25) }
        .onChange(of: model.textScale) { _, _ in sendViewport(after: 0.25); client.noteAction() }
        .onChange(of: client.remoteRoute) { _, _ in sendViewport() }
        .onChange(of: client.hostDesktopDisplay) { _, _ in model.stepTowardDesktop(client) }
        .onReceive(NotificationCenter.default.publisher(for: SettingsWindow.pairThisMac)) { note in
            if note.object as? StreamClient === client { openPairingOverlay() }
        }
        .onChange(of: linkReportLine, initial: true) { _, _ in updateLinkLine() }
        .onReceive(NotificationCenter.default.publisher(for: .NSProcessInfoPowerStateDidChange).receive(on: RunLoop.main)) { _ in
            sendViewport(after: 0.25)
        }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didChangeScreenNotification).receive(on: RunLoop.main)) { _ in
            sendViewport(after: 0.25)
        }
    }

    private var windowTitle: String {
        let mac = client.macName.isEmpty ? "Mac" : client.macName
        if case .window(let id) = client.active, let w = client.windows.first(where: { $0.id == id }) {
            return "\(w.appName) on \(mac)"
        }
        return client.active == .desktop ? "\(mac): Desktop" : mac
    }

    // MARK: The picture

    private var picture: some View {
        ZStack {
            Color.black
            ZoomedStreamView(client: client, zoom: model.zoom)
            StreamInput(client: client, zoom: model.zoom, focusRequest: model.focusPicture)
            LockedMacShade(client: client)
            VStack {
                LinkLineView(text: streamLine, lines: client.lockView ? 3 : 2)
                Spacer()
                HStack {
                    Spacer()
                    if clipboardChipAllowed { ClipboardChip(client: client).padding(16) }
                }
            }
            .allowsHitTesting(clipboardChipAllowed && (client.clipboardChip || client.clipboardNote != nil))
            if client.active == .none, client.lockShade == nil {
                Text(client.windows.isEmpty ? "Waiting for \(client.macName.isEmpty ? "the Mac" : client.macName)…"
                                            : "Choose a window or an app in the sidebar, or Desktop.")
                    .foregroundStyle(.secondary)
                    .allowsHitTesting(false)
            }
        }
        .clipped()
        .onGeometryChange(for: CGSize.self, of: { $0.size }) { panelSize = $0; model.paneSize = $0 }
        .onChange(of: clipboardChipOnScreen, initial: true) { _, on in client.clipboardChipShown(on) }
    }

    // MARK: The link's line and the clipboard chip

    private var linkReportLine: String? {
        let host = client.settings.host
        return AwayCopy.streamLine(link: host?.link, away: host?.away, mac: client.macName.isEmpty ? "the Mac" : client.macName)
    }

    private var linkLineAllowed: Bool { !model.pairingOverlay }
    private var clipboardChipAllowed: Bool { linkLineAllowed }
    private var clipboardChipOnScreen: Bool { clipboardChipAllowed && client.clipboardChip && client.clipboardNote == nil }

    private var streamLine: String? {
        if client.lockView { return linkLineAllowed ? LockedMac.viewLine : nil }
        return linkLine.visible ? linkLine.text : nil
    }

    private func updateLinkLine() {
        if let words = linkLine.update(report: linkReportLine, allowed: linkLineAllowed, now: ProcessInfo.processInfo.systemUptime) {
            UIAccessibility.post(notification: .announcement, argument: words)
        }
        linkLineCheck?.cancel()
        linkLineCheck = nil
        guard let at = linkLine.recheckAt else { return }
        linkLineCheck = Task { @MainActor in
            try? await Task.sleep(for: .seconds(max(0.01, at - ProcessInfo.processInfo.systemUptime)))
            if !Task.isCancelled { updateLinkLine() }
        }
    }

    // MARK: Viewport

    /// Tells the host the picture's size and text scale, now or after `delay`; a newer call replaces a
    /// pending one, so a live resize sends only where it settles.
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
                                         scale: model.textScale, fps: fps))
        }
    }

    /// While the Desktop streams: a still of it 2 s in (its keyframe has come by then) and every 30 s
    /// after, for the strip's Desktop tile. Cancelled when the Desktop stops showing.
    private func keepDesktopPicture() async {
        guard client.active == .desktop else { return }
        try? await Task.sleep(for: .seconds(2))
        while !Task.isCancelled, client.active == .desktop {
            let picture = await withCheckedContinuation { done in client.decodeKeptKeyframe { done.resume(returning: $0) } }
            if let picture, client.active == .desktop { model.desktopPicture = NSImage(cgImage: picture, size: .zero) }
            try? await Task.sleep(for: .seconds(30))
        }
    }

        private func openPairingOverlay() {
        switch client.pairing {
        case .working, .idle: break
        case .failed, .paired: client.pairing = .idle
        }
        model.pairingOverlay = true
    }
}

/// The streamed window's own control, at the right end of the strip right above it: the app's icon and
/// name, which open its menus under it (RemoteMenuBar), and Aa, the text size the Mac sizes the window
/// for (TextScale's detents). Only while a window streams.
private struct StreamAppButton: View {
    @ObservedObject var client: StreamClient
    let window: WindowInfo
    @Binding var scale: Double?
    /// Where the button is in the window, so its menus open right under it.
    @State private var frame: CGRect = .zero

    var body: some View {
        HStack(spacing: 0) {
            Button { RemoteMenuBar.shared.popUpMenus(for: client, under: frame) } label: {
                HStack(spacing: 6) {
                    AppIcon(image: client.icons[window.bundleID], name: window.appName, size: 18, radius: 5, fontSize: 8)
                    Text(window.appName).font(.callout.weight(.semibold)).lineLimit(1)
                    if client.menus.hasMenus {
                        Image(systemName: "chevron.down").font(.caption2.weight(.semibold)).foregroundStyle(.secondary)
                    }
                }
                .padding(.leading, 7)
                .padding(.trailing, 10)
                .frame(height: 30)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .disabled(!client.menus.hasMenus)
            .help(client.menus.hasMenus ? "\(window.appName)’s menus" : window.appName)

            Divider().frame(height: 16)

            textScale
        }
        .fixedSize()
        .glassSurface(Capsule(style: .continuous), interactive: true)
        .onGeometryChange(for: CGRect.self, of: { $0.frame(in: .global) }) { frame = $0 }
    }

    private var textScale: some View {
        let offered = client.textScaleOffersOff
        let position = TextScale.position(of: scale, offered: offered)
        return Menu {
            Picker("Text Size", selection: Binding(get: { position }, set: { scale = TextScale.scale(at: $0) })) {
                ForEach(TextScale.detents(offered: offered), id: \.self) { Text(TextScale.title(at: $0)).tag($0) }
            }
            .pickerStyle(.inline)
        } label: {
            Text("Aa").font(.callout.weight(.semibold))
                .frame(width: 38, height: 30)
                .contentShape(Rectangle())
        }
        .menuStyle(.button)
        .buttonStyle(.plain)
        .menuIndicator(.hidden)
        .disabled(!client.textScaleSelectable)
        .opacity(client.textScaleSelectable ? 1 : 0.4)
        .accessibilityLabel("Text size, \(TextScale.title(at: position))")
        .help(client.textScaleSelectable ? "Text size: \(TextScale.title(at: position)). Pane sizes the window on the Mac so its text shows at this size."
                                         : client.textScaleUnavailableHint)
    }
}

// MARK: - The window strip

struct WindowStrip: View {
    @ObservedObject var client: StreamClient
    var desktopPicture: NSImage?
    @State private var dragging: UInt32?

    var body: some View {
        let windows = client.orderedWindows
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 14) {
                DesktopThumbnail(client: client, picture: desktopPicture)
                ForEach(Array(windows.enumerated()), id: \.element.id) { index, window in
                    WindowThumbnail(client: client, window: window, index: index, count: windows.count)
                        .onDrag {
                            dragging = window.id
                            return NSItemProvider(object: String(window.id) as NSString)
                        }
                        .onDrop(of: [.text], delegate: StripDrop(target: window.id, client: client, dragging: $dragging))
                }
            }
            .padding(.vertical, 6)
            .padding(.horizontal, 6)
        }
        .frame(maxWidth: .infinity)
        .mask(LinearGradient(stops: [.init(color: .black, location: 0), .init(color: .black, location: 0.92),
                                     .init(color: .clear, location: 1)], startPoint: .leading, endPoint: .trailing))
    }
}

/// Reorders the strip as a dragged thumbnail passes over another, as the iOS strip's lift does.
private struct StripDrop: DropDelegate {
    let target: UInt32
    let client: StreamClient
    @Binding var dragging: UInt32?

    func dropEntered(info: DropInfo) {
        guard let id = dragging, id != target,
              let to = client.orderedWindows.firstIndex(where: { $0.id == target }) else { return }
        withAnimation(.spring(duration: 0.3, bounce: 0.15)) { client.moveWindow(id, to: to) }
    }
    func dropUpdated(info: DropInfo) -> DropProposal? { DropProposal(operation: .move) }
    func performDrop(info: DropInfo) -> Bool {
        dragging = nil
        client.persistWindowOrder()
        return true
    }
}

private struct WindowThumbnail: View {
    @ObservedObject var client: StreamClient
    let window: WindowInfo
    let index: Int
    let count: Int
    @Environment(\.openWindow) private var openWindow
    @State private var hover = false
    private var isActive: Bool { client.active == .window(window.id) }

    /// Pop Out needs the Mac's ID: a Mac this device has saved (its verified kind 18), which the new
    /// window dials as a session of its own.
    private var popOutMacID: String? { client.macInfoSaved ? client.macInfo?.macID : nil }

    private func popOut() {
        guard let macID = popOutMacID else { return }
        PopOutRows.leave(from: client, for: macID)
        openWindow(id: "popout", value: PopOutRequest(macID: macID, window: window))
    }

    var body: some View {
        Button { client.select(.window(window.id)) } label: { card }
            .buttonStyle(.plain)
            .onHover { hover = $0 }
            .help("\(window.appName): \(window.title)")
            .contextMenu {
                Button("Show") { client.select(.window(window.id)) }
                Button("Pop Out in New Window") { popOut() }.disabled(popOutMacID == nil)
                Divider()
                Button("Close Window") { client.command(.close, window: window.id) }
                Button("Minimize Window") { client.command(.minimize, window: window.id) }
                Button("Full Screen") { client.command(.fullScreen, window: window.id) }
                Divider()
                Button("Move Left") { move(-1) }.disabled(index == 0)
                Button("Move Right") { move(1) }.disabled(index >= count - 1)
            }
            .accessibilityLabel("\(window.appName) window: \(window.title)" + (isActive ? ", showing now" : ""))
            .accessibilityAction(named: "Pop out in new window") { popOut() }
            .accessibilityAction(named: "Close window") { client.command(.close, window: window.id) }
            .accessibilityAction(named: "Minimize window") { client.command(.minimize, window: window.id) }
            .accessibilityAction(named: "Full screen") { client.command(.fullScreen, window: window.id) }
    }

    private func move(_ step: Int) {
        client.moveWindow(window.id, to: index + step)
        client.persistWindowOrder()
    }

    private var card: some View {
        preview
            .frame(width: 96, height: 58)
            .clipShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 9, style: .continuous).strokeBorder(Color.primary.opacity(0.12), lineWidth: 1))
            .overlay {
                if isActive {
                    RoundedRectangle(cornerRadius: 13, style: .continuous).strokeBorder(Palette.accent, lineWidth: 2).padding(-4)
                }
            }
            .overlay(alignment: .topLeading) { if hover { lights.padding(5) } }
            .overlay(alignment: .bottomLeading) {
                AppIcon(image: client.icons[window.bundleID], name: window.appName, size: 20, radius: 6, fontSize: 9)
                    .padding(2)
                    .glassSurface(RoundedRectangle(cornerRadius: 7, style: .continuous))
                    .offset(x: -5, y: 5)
            }
            .scaleEffect(hover ? 1.04 : 1)
            .animation(.easeOut(duration: 0.12), value: hover)
            .padding(.leading, 5)
            .padding(.bottom, 5)
    }

    /// The window's traffic lights, as on the Mac itself: shown while the pointer is over its thumbnail.
    private var lights: some View {
        HStack(spacing: 5) {
            light(.close, Color(red: 1, green: 0.37, blue: 0.34), "xmark", "Close")
            light(.minimize, Color(red: 1, green: 0.74, blue: 0.18), "minus", "Minimize")
            light(.fullScreen, Color(red: 0.16, green: 0.78, blue: 0.25), "arrow.up.left.and.arrow.down.right", "Full Screen")
        }
    }

    private func light(_ action: WindowCommand.Action, _ color: Color, _ symbol: String, _ label: String) -> some View {
        Button { client.command(action, window: window.id) } label: {
            ZStack {
                Circle().fill(color).frame(width: 12, height: 12)
                Image(systemName: symbol).font(.system(size: 6.5, weight: .heavy)).foregroundStyle(.black.opacity(0.6))
            }
        }
        .buttonStyle(.plain)
        .help("\(label) window")
    }

    @ViewBuilder private var preview: some View {
        if let image = client.thumbnails[window.id] {
            Image(nsImage: image).resizable().aspectRatio(contentMode: .fill)
        } else {
            VStack(spacing: 0) { Palette.thumbTitleBar.frame(height: 8); Palette.thumbBody }
        }
    }
}

/// The Desktop, always first in the strip, in the same card as a window: a still of the Desktop once it
/// has streamed (StreamScreenModel.desktopPicture), a desktop badge where a window has its app's icon.
/// On a Mac with several displays, clicking it again while it shows steps to the next one (its dots say
/// which).
private struct DesktopThumbnail: View {
    @ObservedObject var client: StreamClient
    let picture: NSImage?
    @State private var hover = false

    var body: some View {
        let button = client.desktopButton
        let isActive = client.active == .desktop
        Button { client.tapDesktop() } label: {
            preview
                .frame(width: 96, height: 58)
                .clipShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: 9, style: .continuous).strokeBorder(Color.primary.opacity(0.12), lineWidth: 1))
                .overlay {
                    if isActive {
                        RoundedRectangle(cornerRadius: 13, style: .continuous).strokeBorder(Palette.accent, lineWidth: 2).padding(-4)
                    }
                }
                .overlay(alignment: .bottom) { stops(button).padding(.bottom, 5) }
                .overlay(alignment: .bottomLeading) {
                    Image(systemName: "desktopcomputer")
                        .font(.system(size: 11, weight: .semibold))
                        .frame(width: 20, height: 20)
                        .padding(2)
                        .glassSurface(RoundedRectangle(cornerRadius: 7, style: .continuous))
                        .offset(x: -5, y: 5)
                }
                .scaleEffect(hover ? 1.04 : 1)
                .animation(.easeOut(duration: 0.12), value: hover)
                .padding(.leading, 5)
                .padding(.bottom, 5)
        }
        .buttonStyle(.plain)
        .onHover { hover = $0 }
        .help(button.accessibilityHint ?? button.accessibilityLabel)
        .accessibilityLabel(button.accessibilityLabel + (isActive ? ", showing now" : ""))
    }

    @ViewBuilder private var preview: some View {
        if let picture {
            Image(nsImage: picture).resizable().aspectRatio(contentMode: .fill)
        } else {
            ZStack {
                Palette.thumbBody
                Text(client.desktopButton.label).font(.system(size: 10.5, weight: .medium)).foregroundStyle(.secondary)
            }
        }
    }

    /// Which display shows, on a Mac with several: a dot each (a counter past a few).
    @ViewBuilder private func stops(_ button: DesktopDisplays.Button) -> some View {
        if let counter = button.counter {
            Text(counter).font(.system(size: 8, weight: .semibold)).padding(.horizontal, 5).padding(.vertical, 2)
                .glassSurface(Capsule())
        } else if button.dots > 1 {
            HStack(spacing: 3) {
                ForEach(1...button.dots, id: \.self) { i in
                    Circle().fill(i == button.lit ? Palette.accent : Color.primary.opacity(0.5)).frame(width: 4, height: 4)
                }
            }
            .padding(.horizontal, 5).padding(.vertical, 3)
            .glassSurface(Capsule())
        }
    }
}

struct AppIcon: View {
    let image: NSImage?
    let name: String
    let size: CGFloat
    let radius: CGFloat
    let fontSize: CGFloat

    var body: some View {
        Group {
            if let image {
                Image(nsImage: image).resizable().aspectRatio(contentMode: .fill)
            } else {
                Palette.iconFallback.overlay(Text(String(name.prefix(2)))
                    .font(.system(size: fontSize, weight: .semibold)).foregroundStyle(.white))
            }
        }
        .frame(width: size, height: size)
        .clipShape(RoundedRectangle(cornerRadius: radius, style: .continuous))
    }
}

// MARK: - Over the picture

struct LinkLineView: View {
    let text: String?
    var lines = 2

    var body: some View {
        ZStack {
            if let text {
                Text(text)
                    .font(.callout)
                    .multilineTextAlignment(.center)
                    .lineLimit(lines)
                    .padding(.horizontal, 14)
                    .padding(.vertical, 7)
                    .glassSurface(Capsule(style: .continuous))
                    .transition(.opacity)
            }
        }
        .padding(.top, 10)
        .frame(maxWidth: .infinity, alignment: .top)
        .allowsHitTesting(false)
        .animation(.easeOut(duration: 0.2), value: text)
    }
}

/// What covers the picture while the Mac shows nothing of itself (locked, another user, unlocking).
struct LockedMacShade: View {
    @ObservedObject var client: StreamClient

    var body: some View {
        ZStack {
            if let shade = client.lockShade {
                Palette.panel
                VStack(spacing: 10) {
                    if shade == .unlocking {
                        ProgressView()
                    } else {
                        Image(systemName: shade == .locked(.otherUser) ? "person.2.fill" : "lock.fill")
                            .font(.system(size: 28)).foregroundStyle(Palette.muted)
                    }
                    Text(LockedMac.title(mac: client.macName, shade: shade))
                        .font(.headline).foregroundStyle(Palette.text).multilineTextAlignment(.center)
                    if let detail = LockedMac.detail(shade: shade, paired: client.settings.host?.sessionPaired) {
                        Text(detail).font(.subheadline).foregroundStyle(Palette.muted)
                            .multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true)
                    }
                }
                .padding(24)
                .frame(maxWidth: 440)
                .accessibilityElement(children: .combine)
                .transition(.opacity)
            }
        }
        .allowsHitTesting(false)
        .animation(.easeOut(duration: 0.2), value: client.lockShade)
    }
}

/// "Paste on ‹Mac›": what was copied here, offered to the Mac's clipboard (ClipboardPolicy). Pane
/// never reads this Mac's clipboard by itself: only Paste reads it.
struct ClipboardChip: View {
    @ObservedObject var client: StreamClient
    @AppStorage(StreamClient.pasteRightAwayKey) private var pasteRightAway = true
    private var mac: String { client.macName.isEmpty ? "the Mac" : client.macName }

    var body: some View {
        ZStack(alignment: .trailing) {
            if let note = client.clipboardNote {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Image(systemName: note.warning ? "exclamationmark.triangle.fill" : "checkmark.circle.fill")
                        .foregroundStyle(note.warning ? Color.orange : Palette.accent)
                    Text(note.text).fixedSize(horizontal: false, vertical: true)
                }
                .font(.callout)
                .padding(.horizontal, 14).padding(.vertical, 9)
                .glassSurface(Capsule(style: .continuous))
                .accessibilityLabel(note.spoken)
                .transition(.opacity)
            } else if client.clipboardChip {
                HStack(spacing: 10) {
                    Image(systemName: "doc.on.clipboard").foregroundStyle(Palette.muted)
                    VStack(alignment: .leading, spacing: 1) {
                        Text(ClipboardPolicy.Copy.chipTitle(mac: mac)).font(.callout.weight(.semibold)).lineLimit(1)
                        Text(ClipboardPolicy.Copy.chipSubtitle(rightAway: pasteRightAway)).font(.caption).foregroundStyle(Palette.muted)
                    }
                    Button("Paste") {
                        if let text = NSPasteboard.general.string(forType: .string) { client.sendClipboard([text]) }
                    }
                    .glassButtonStyle(prominent: true)
                    Button { client.dismissClipboardChip() } label: { Image(systemName: "xmark") }
                        .buttonStyle(.plain).foregroundStyle(Palette.muted)
                        .help(ClipboardPolicy.Copy.dismiss)
                }
                .padding(.leading, 14).padding(.trailing, 10).padding(.vertical, 7)
                .glassSurface(Capsule(style: .continuous))
                .transition(.opacity)
            }
        }
        .animation(.easeOut(duration: 0.2), value: client.clipboardChip)
        .animation(.easeOut(duration: 0.2), value: client.clipboardNote)
    }
}
