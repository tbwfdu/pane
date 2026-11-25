// Ported from Sill's iOS client (iOSClient/ContentView.swift: ConnectScreen, VersionLine and the
// VersionLabel extension), Apache-2.0. macOS changes: no Duo fold, page or portrait layout (a
// centred column whose tile grid grows with the window), no camera (the cards always type the
// code), AppKit pasteboard, hover highlights, `.help` tooltips, and "Mac" where iOS says
// "iPad" or "iPhone" for this device. DEBUG launch-argument hooks are left out.

import AppKit
import SwiftUI
import StreamProtocol

/// The connect screen's colours, the iOS client's `Palette` values that it uses. Kept under its own
/// name so this file never depends on, or collides with, a port of the stream screen's palette.
enum ConnectPalette {
    static let control = Palette.control
    static let accent = Palette.accent
    static let text = Palette.text
    static let muted = Palette.muted
    static let iconFallback = Palette.iconFallback
}


/// What the connect screen's copy calls this device. `StreamClient.deviceWord` answers "iPad" on a
/// Mac (it reads the idiom, which is never `.phone` here), so the screen says "Mac" itself.
let connectDeviceWord = "Mac"

/// Before a Mac is picked: the Macs the browsers found and the saved ones they do not list, as rows
/// or as tiles with each Mac's last picture (ConnectionList), each ending in how it is reachable
/// ("Wired", "Wi-Fi", "Direct", "Remote") or, at home, what a click does first ("Not paired",
/// "Update Sill"); the status line; when none turns up on the network, why, with Search Nearby; and
/// Add a Mac… last, which unfolds the pairing card in the column's place. When a click's ask makes
/// the Mac show its code, the home card unfolds there instead, for that row. A saved Mac's row has a
/// context menu: Connect or Connect Remotely, Group, Show as List/Tiles, Remove Preview Picture, and
/// Forget. Along the bottom, a footer says what else Sill needs, links support and the privacy
/// policy, and shows this app's version.
struct ConnectScreen: View {
    @ObservedObject var client: StreamClient
    @State private var adding: Bool
    /// The home card's Mac: a click on its row asked, and the Mac shows its code (`homeAsk`). Kept
    /// through the pairing's end, "Paired with…", while the session after it comes up.
    @State private var homeCard: String?
    @AccessibilityFocusState private var titleFocused: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// Rows or tiles (ConnectionList): what the switch beside the title or a saved Mac's menu stored,
    /// nil while nothing is, which `ConnectionList.storedStyle` reads as the default (tiles).
    @AppStorage(ConnectionList.styleKey) private var styleRaw: String?
    /// The saved Mac whose New Group… alert is up, and the name typed there.
    @State private var newGroupFor: String?
    @State private var newGroupName = ""

    private var style: ConnectionList.Style { ConnectionList.storedStyle(styleRaw) }

    init(client: StreamClient, adding: Bool = false) {
        self.client = client
        _adding = State(initialValue: adding)
        _homeCard = State(initialValue: client.homeAsk.flatMap { $0.phase == .shown ? $0.name : nil })
    }

    /// A card is up in the rows' place: Add a Mac, or the home card.
    private var carded: Bool { adding || homeCard != nil }

    /// "Pair with Mac mini" over the home card; "Add a Mac" over Add a Mac and an outside link's
    /// confirmation.
    private var title: String {
        if client.pendingLink != nil || adding { return "Add a Mac" }
        if let mac = homeCard { return DiscoveryPolicy.HomeCopy.cardTitle(mac: mac) }
        return "Connect to a Mac"
    }

    private var device: String { connectDeviceWord }

    /// The column's width: narrow for a card or the list, and for tiles as wide as the window allows
    /// (up to 960 pt), so the adaptive grid adds a column as the window grows.
    private func columnWidth(_ windowWidth: CGFloat) -> CGFloat {
        let room = max(280, windowWidth - 48)
        if carded || client.pendingLink != nil { return min(room, 460) }
        return style == .tiles ? min(room, 960) : min(room, 520)
    }

    var body: some View {
        GeometryReader { geo in
            let width = columnWidth(geo.size.width)
            ScrollView(.vertical) {
                VStack(spacing: 24) {
                    Spacer(minLength: 0)
                    column
                        .frame(width: width, alignment: .leading)
                    Spacer(minLength: 0)
                    footer
                        .frame(width: width, alignment: .leading)
                }
                .padding(.vertical, 24)
                .frame(maxWidth: .infinity, minHeight: geo.size.height)
            }
            .scrollBounceBehavior(.basedOnSize)
        }
        .alert("New Group", isPresented: Binding(get: { newGroupFor != nil }, set: { if !$0 { newGroupFor = nil } })) {
            TextField("Name", text: $newGroupName)
            // A blank name, or Other (where the Macs with no group already are), names no group: Add
            // would only take the Mac out of the one it is in.
            Button("Add") { if let id = newGroupFor { client.setGroup(newGroupName, for: id) } }
                .disabled(ConnectionList.cleanGroup(newGroupName) == nil)
            Button("Cancel", role: .cancel) {}
        }
        // The list hides the pictures and keeps their files, and tiles show them again at once
        // (ConnectionList.previewPlan); none is taken while the list shows.
        .onChange(of: styleRaw) { _, raw in
            client.syncPreviews(to: ConnectionList.storedStyle(raw))
        }
        .onChange(of: client.pairing) { old, new in
            // Paired but no session came (10 s): the card closes, and the Mac is a saved row.
            if case .paired = old, new == .idle, !client.connected { fold() }
        }
        .onChange(of: client.homeAsk) { _, ask in
            if let ask, ask.phase == .shown {
                // The Mac shows its code: the home card for that row.
                if homeCard != ask.name { unfoldHome(ask.name) }
            } else if ask == nil, homeCard != nil {
                // The ask ended while the card was up. A pairing that went through keeps the card
                // ("Paired with…") until the session comes, or the 10 s above fold it.
                switch client.pairing {
                case .working, .paired: break
                case .idle, .failed: foldHome()
                }
            }
        }
        // VoiceOver hears each status line: a remote dial and why it failed, a reconnect, "Stopped
        // trying…", "… is saved", Forget, and the line a session ended with.
        .onAppear {
            announce(client.status)
            // The style changed in another window while this one streamed: its pictures follow it.
            client.syncPreviews(to: ConnectionList.storedStyle(styleRaw))
        }
        .onChange(of: client.status) { _, line in announce(line) }
    }

    /// Not the idle "Looking for Macs…" lines, which change as the search does.
    private func announce(_ line: String) {
        guard !line.isEmpty, line != StreamClient.lookingOnNetwork, line != StreamClient.lookingNearby else { return }
        AccessibilityNotification.Announcement(line).post()
    }

    /// The switch beside the title, and Show as List/Tiles in a saved Mac's menu: stores the other
    /// style, the person's choice from then on, in every window.
    private func toggleStyle() {
        styleRaw = style.toggled.rawValue
    }

    // MARK: The column

    private var column: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .center, spacing: 12) {
                Text(title)
                    .font(.system(size: 20, weight: .semibold))
                    .foregroundStyle(ConnectPalette.text)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityAddTraits(.isHeader)
                    .accessibilityFocused($titleFocused)
                    .frame(maxWidth: .infinity, alignment: .leading)
                // The switch between rows and tiles, whichever is on and whether or not a Mac is
                // listed; only a card, which takes the title's place, and a link's confirmation
                // leave it out.
                if !carded, client.pendingLink == nil {
                    Picker("Show as", selection: Binding(get: { style }, set: { styleRaw = $0.rawValue })) {
                        Image(systemName: "square.grid.2x2").tag(ConnectionList.Style.tiles)
                            .accessibilityLabel("Tiles")
                        Image(systemName: "list.bullet").tag(ConnectionList.Style.list)
                            .accessibilityLabel("List")
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .fixedSize()
                    .help(style == .tiles ? "Show as list" : "Show as tiles")
                }
            }
            .padding(.horizontal, 10)

            if let link = client.pendingLink {
                LinkConfirmation(link: link, pair: {
                    // The card shows the pairing's progress; should it fail, the typed path is there
                    // to try again. Add a Mac's card, even over the home card: the link may name
                    // another Mac.
                    adding = true
                    client.confirmPendingLink()
                }, cancel: { client.cancelPendingLink() })
                .padding(.horizontal, 10)
                .padding(.top, 4)
            } else if adding {
                AddMacCard(client: client, close: fold)
                    .padding(.horizontal, 10)
                    .padding(.top, 4)
                    .transition(reduceMotion ? .opacity : .opacity.combined(with: .move(edge: .top)))
            } else if let mac = homeCard {
                AddMacCard(client: client, close: fold, home: mac)
                    .padding(.horizontal, 10)
                    .padding(.top, 4)
                    .transition(reduceMotion ? .opacity : .opacity.combined(with: .move(edge: .top)))
            } else {
                rows
            }
        }
    }

    @ViewBuilder private var rows: some View {
        Text(client.status)
            .font(.system(size: 13))
            .foregroundStyle(ConnectPalette.muted)
            .fixedSize(horizontal: false, vertical: true)
            .textSelection(.enabled)
            .padding(.horizontal, 10)
            .padding(.bottom, 4)

        // A Mac that no longer serves this version said so (GoodbyePolicy's "update", its words the
        // status line above): where to get the new one, while the status line still says why.
        if let notice = client.notice, notice.storeLink, notice.text == client.status, let url = SillLinks.appStore {
            Link(destination: url) {
                Label("Update Sill in the App Store", systemImage: "arrow.down.app")
                    .font(.system(size: 14, weight: .semibold))
                    .foregroundStyle(ConnectPalette.accent)
            }
            .buttonStyle(.plain)
            .padding(.horizontal, 10)
            .help("Opens the App Store.")
        }

        // A pairing that failed with no card up (a sill:// link that was not one): says why here,
        // since there is no card to say it in.
        if case .failed(let problem) = client.pairing {
            ProblemLine(text: problem.text)
                .padding(.horizontal, 10)
        }

        // Every row of one Mac in its group, a row taken for it by its name too (ConnectionList.tileMac).
        let sections = ConnectionList.sections(for: client.macs, macID: { ConnectionList.tileMac(macID: $0.macID, savedByName: $0.savedByName) },
                                               groups: client.macGroups)
        if style == .list, sections.count <= 1, sections.first?.title == nil {
            VStack(spacing: 2) {
                ForEach(client.macs) { mac in macRow(mac) }
            }
        } else {
            ForEach(Array(sections.enumerated()), id: \.offset) { _, section in
                if let sectionTitle = section.title {
                    Text(sectionTitle)
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(ConnectPalette.muted)
                        .padding(.horizontal, 10)
                        .padding(.top, 6)
                        .accessibilityAddTraits(.isHeader)
                }
                if style == .tiles {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 190, maximum: 300), spacing: 12)], spacing: 12) {
                        ForEach(section.items) { mac in macTile(mac) }
                    }
                    .padding(.horizontal, 10)
                } else {
                    VStack(spacing: 2) {
                        ForEach(section.items) { mac in macRow(mac) }
                    }
                }
            }
        }

        if client.showsNearbyHint {
            Text("The Mac you want to reach has to be on the same Wi\u{2011}Fi network as this \(device), or have Direct Wireless Connection turned on in Sill. Away from home, add it once with a code from that Mac.")
                .font(.system(size: 13))
                .foregroundStyle(ConnectPalette.muted)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 10)
                .padding(.top, 4)
            // Once the nearby search runs, a line in the button's place says so, whatever the status
            // line says, at the button's height so nothing moves.
            if client.searchingNearby {
                Text("Also looking nearby")
                    .font(.system(size: 14))
                    .foregroundStyle(ConnectPalette.muted)
                    .frame(minHeight: 28, alignment: .leading)
                    .padding(.horizontal, 10)
            } else {
                Button("Search Nearby") {
                    client.searchNearby()
                    AccessibilityNotification.Announcement("Also looking nearby").post()
                }
                .glassButtonStyle()
                .frame(minHeight: 28)
                .padding(.horizontal, 10)
                .help("Also looks for a Mac with Direct Wireless Connection turned on, without a Wi\u{2011}Fi network.")
            }
        }

        // Always the last line, from the first frame, so nothing moves when it is needed.
        Button(action: unfold) {
            Label("Add a Mac\u{2026}", systemImage: "plus")
        }
        .glassButtonStyle(prominent: true)
        .controlSize(.large)
        .padding(.horizontal, 10)
        .padding(.top, 8)
        .help("Pairs this \(device) with a Mac so you can reach it away from home.")
    }

    /// A saved Mac's row or tile: Connect (a Remote row) or Connect Remotely (its network row, to
    /// try the VPN path at home), Group, Show as Tiles/List, Remove Preview Picture, and Forget.
    /// Other Macs' rows have no menu.
    @ViewBuilder private func menu(for mac: FoundMac) -> some View {
        if let id = mac.macID {
            if mac.route == .remote {
                Button { client.connect(to: mac) } label: { Label("Connect", systemImage: "globe") }
            } else if mac.route == .network {
                Button { client.connectRemotely(id) } label: { Label("Connect Remotely", systemImage: "globe") }
            }
            let currentGroup = ConnectionList.cleanGroup(client.macGroups[id])
            Menu {
                Picker("Group", selection: Binding(get: { currentGroup }, set: { client.setGroup($0, for: id) })) {
                    Text("None").tag(String?.none)
                    ForEach(ConnectionList.availableGroups(in: client.macGroups), id: \.self) { group in
                        Text(group).tag(String?.some(group))
                    }
                }
                .pickerStyle(.inline)
                Divider()
                Button { newGroupName = ""; newGroupFor = id } label: {
                    Label("New Group\u{2026}", systemImage: "folder.badge.plus")
                }
            } label: {
                Label(currentGroup.map { "Group: \($0)" } ?? "Group", systemImage: "folder")
            }
            Button {
                toggleStyle()
            } label: {
                Label(style == .tiles ? "Show as List" : "Show as Tiles",
                      systemImage: style == .tiles ? "list.bullet" : "square.grid.2x2")
            }
            if style == .tiles, client.macPreviews[id] != nil {
                Button(role: .destructive) { client.removePreview(for: id) } label: {
                    Label("Remove Preview Picture", systemImage: "photo.badge.minus")
                }
            }
            Divider()
            let name = client.savedMac(id) != nil ? client.displayName(id) : mac.name
            Button(role: .destructive) { client.forget(id) } label: { Label("Forget \(name)", systemImage: "trash") }
        }
    }

    private func macRow(_ mac: FoundMac) -> some View {
        MacRow(mac: mac, highlighted: asking(mac), action: { client.connect(to: mac) })
            .accessibilityLabel(rowLabel(mac))
            .accessibilityHint(rowHint(mac))
            .help(rowHint(mac))
            .contextMenu { menu(for: mac) }
    }

    private func macTile(_ mac: FoundMac) -> some View {
        // Every row of one Mac shows its one picture: Wired, Wi-Fi, Direct and Remote (ConnectionList.tileMac).
        let preview = ConnectionList.tileMac(macID: mac.macID, savedByName: mac.savedByName).flatMap { client.macPreviews[$0] }
        return MacTile(mac: mac, preview: preview, highlighted: asking(mac), action: { client.connect(to: mac) })
            .accessibilityLabel(rowLabel(mac))
            .accessibilityHint(rowHint(mac))
            .help(rowHint(mac))
            .contextMenu { menu(for: mac) }
    }

    /// The row or tile a click's ask is waiting on.
    private func asking(_ mac: FoundMac) -> Bool {
        client.homeAsk.map { $0.phase == .asking && $0.target.row == mac.id } ?? false
    }

    private func rowLabel(_ mac: FoundMac) -> String {
        mac.route == .remote ? "\(mac.name), Remote" : mac.homeWord.label(name: mac.name)
    }

    private func rowHint(_ mac: FoundMac) -> String {
        mac.route == .remote ? "Connects through your VPN or the internet."
            : mac.homeWord.hint(name: mac.name, device: device, direct: mac.direct)
    }

    // MARK: Cards

    private func unfold() {
        client.cancelHomeAsk()      // a click's ask still waiting for its answer: Add a Mac is another way
        client.pairing = .idle
        withAnimation(reduceMotion ? .easeOut(duration: 0.18) : .spring(duration: 0.3, bounce: 0.1)) { adding = true }
        titleFocused = true
    }

    /// The Mac shows its code: its card, on the typed path. The pairing is left as it is.
    private func unfoldHome(_ mac: String) {
        withAnimation(reduceMotion ? .easeOut(duration: 0.18) : .spring(duration: 0.3, bounce: 0.1)) {
            adding = false
            homeCard = mac
        }
        titleFocused = true
    }

    /// Cancel and Esc, on either card: the ask or pairing in flight stops, and the rows come back.
    private func fold() {
        client.cancelPairing()
        withAnimation(.easeOut(duration: 0.18)) {
            adding = false
            homeCard = nil
        }
        titleFocused = true
    }

    /// The home card's ask ended some other way: nothing left to cancel.
    private func foldHome() {
        withAnimation(.easeOut(duration: 0.18)) { homeCard = nil }
        titleFocused = true
    }

    // MARK: The footer

    /// What else Sill needs, where to get it, where to get help, the privacy policy, and this app's
    /// version for a bug report. Muted, footnote size; it wraps rather than truncate.
    private var footer: some View {
        HStack(alignment: .firstTextBaseline, spacing: 12) {
            VStack(alignment: .leading, spacing: 6) {
                Text("Needs the free Sill app on the Mac you connect to.")
                    .foregroundStyle(ConnectPalette.muted)
                    .fixedSize(horizontal: false, vertical: true)
                ViewThatFits(in: .horizontal) {
                    HStack(spacing: 0) { downloadLink; linkSeparator; supportAndPrivacy }
                    VStack(alignment: .leading, spacing: 4) { downloadLink; supportAndPrivacy }
                }
            }
            Spacer(minLength: 0)
            if let version = VersionLabel.shown {
                VersionLine(label: version)
                    .accessibilitySortPriority(-1)
            }
        }
        .accessibilityElement(children: .contain)
        .font(.footnote)
        .padding(.horizontal, 10)
    }

    private var downloadLink: some View {
        footerLink("Get it at \(SillLinks.siteName)", to: SillLinks.download)
    }

    private var supportAndPrivacy: some View {
        HStack(spacing: 0) {
            footerLink("Support", to: SillLinks.support)
            linkSeparator
            footerLink("Privacy Policy", to: SillLinks.privacy)
        }
    }

    /// The dot between two links on a line. VoiceOver skips it.
    private var linkSeparator: some View {
        Text(" \u{00B7} ")
            .foregroundStyle(ConnectPalette.muted)
            .accessibilityHidden(true)
    }

    private func footerLink(_ title: String, to url: URL) -> some View {
        Link(destination: url) {
            Text(title).foregroundStyle(ConnectPalette.accent)
        }
        .buttonStyle(.plain)
        .help(url.absoluteString)
    }
}

// MARK: - Rows and tiles

/// One Mac in the list: icon, name, and how it is reachable (or what a click does first), lit while
/// the pointer is over it or while a click's ask waits on it.
private struct MacRow: View {
    let mac: FoundMac
    let highlighted: Bool
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                ZStack {
                    RoundedRectangle(cornerRadius: 8, style: .continuous).fill(ConnectPalette.iconFallback)
                    Image(systemName: mac.route == .remote ? "globe" : "desktopcomputer")
                        .font(.system(size: 15))
                        .foregroundStyle(.white)
                }
                .frame(width: 30, height: 30)
                Text(mac.name)
                    .font(.system(size: 14))
                    .foregroundStyle(ConnectPalette.text)
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .frame(maxWidth: .infinity, alignment: .leading)
                if let word = mac.word {
                    // Whole, on one line, whatever the name's length: the name truncates instead.
                    Text(word)
                        .font(.system(size: 12))
                        .foregroundStyle(ConnectPalette.muted)
                        .fixedSize()
                }
            }
            .padding(.horizontal, 10)
            .frame(height: 44)
            .frame(maxWidth: .infinity)
            .background(RoundedRectangle(cornerRadius: 9, style: .continuous)
                .fill(highlighted ? ConnectPalette.accent.opacity(0.22)
                                  : (hovering ? ConnectPalette.control : Color.clear)))
            .contentShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
    }
}

/// One Mac as a tile: its last picture (or a computer symbol), its name and its word.
private struct MacTile: View {
    let mac: FoundMac
    let preview: NSImage?
    let highlighted: Bool
    let action: () -> Void
    @State private var hovering = false

    private var shape: RoundedRectangle { RoundedRectangle(cornerRadius: 12, style: .continuous) }

    var body: some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 0) {
                // The band sets the size; the picture fills it as an overlay, which never sizes the
                // tile, and is clipped to it.
                Rectangle()
                    .fill(ConnectPalette.iconFallback.opacity(0.35))
                    .frame(height: 112)
                    .overlay {
                        if let preview {
                            Image(nsImage: preview)
                                .resizable()
                                .scaledToFill()
                        } else {
                            Image(systemName: mac.route == .remote ? "globe" : "desktopcomputer")
                                .font(.system(size: 28))
                                .foregroundStyle(.white.opacity(0.85))
                        }
                    }
                    .clipped()
                VStack(alignment: .leading, spacing: 2) {
                    Text(mac.name)
                        .font(.system(size: 14, weight: .medium))
                        .foregroundStyle(ConnectPalette.text)
                        .lineLimit(1)
                        .truncationMode(.tail)
                    if let word = mac.word {
                        Text(word)
                            .font(.system(size: 12))
                            .foregroundStyle(ConnectPalette.muted)
                            .lineLimit(1)
                    }
                }
                .padding(.horizontal, 10)
                .padding(.vertical, 8)
                .frame(maxWidth: .infinity, minHeight: 46, alignment: .leading)
            }
            .clipShape(shape)
            .glassSurface(shape, interactive: true)
            .overlay {
                // Only the Mac being asked gets an outline: glass needs no other border.
                if highlighted { shape.strokeBorder(ConnectPalette.accent.opacity(0.7), lineWidth: 1.5) }
            }
            .contentShape(shape)
            .scaleEffect(hovering ? 1.015 : 1)
            .animation(.easeOut(duration: 0.12), value: hovering)
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
    }
}

// MARK: - The version line

/// This app's version and build, "Sill 0.6.2 (1400)" (VersionLabel), at the bottom of the connect
/// screen's footer and as the Settings panel's last line, muted, at the size of the text around it.
/// One element for VoiceOver, "Sill version 0.6.2, build 1400". A right-click offers Copy, which
/// puts the words shown on the clipboard for a bug report; VoiceOver has it as an action.
struct VersionLine: View {
    let label: VersionLabel

    var body: some View {
        Text(label.text)
            .foregroundStyle(ConnectPalette.muted)
            .fixedSize(horizontal: false, vertical: true)
            .contextMenu {
                Button("Copy", systemImage: "doc.on.doc", action: copy)
            }
            .accessibilityLabel(label.spoken)
            .accessibilityAction(named: "Copy", copy)
    }

    private func copy() {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(label.text, forType: .string)
    }
}

extension VersionLabel {
    /// This app's, from its bundle's Info.plist; nil for a bare binary with no bundle values.
    static let shown: VersionLabel? = VersionLabel(info: Bundle.main.infoDictionary)
}
