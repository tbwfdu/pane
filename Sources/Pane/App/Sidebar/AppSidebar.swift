import AppKit
import SwiftUI
import StreamProtocol

// The sidebar of a stream window: the Mac, its Desktop, its open windows, this Mac's favourite apps and
// every app installed there, searchable. A native sidebar list, so it takes the system's Liquid Glass.
// It replaces the iOS client's Apps drawer: picking a row shows that window, steps the Desktop to that
// display, or shows (launching if needed) that app.

/// Favourite apps, this Mac's own (never sent to the host), kept per host Mac. Keyed by the Mac's name,
/// the only name for it that lasts across its launches here (assumption: two hosts with one name share
/// a list).
@Observable @MainActor
final class FavouritesStore {
    static let shared = FavouritesStore()
    private static let key = "WindowSill.favourites"
    private var lists: [String: [String]]

    private init() {
        lists = UserDefaults.standard.dictionary(forKey: Self.key) as? [String: [String]] ?? [:]
    }

    func favourites(on mac: String) -> [String] { lists[mac] ?? [] }

    func contains(_ bundleID: String, on mac: String) -> Bool { favourites(on: mac).contains(bundleID) }

    func toggle(_ bundleID: String, on mac: String) {
        guard !mac.isEmpty else { return }
        var list = favourites(on: mac)
        if let i = list.firstIndex(of: bundleID) { list.remove(at: i) } else { list.append(bundleID) }
        lists[mac] = list
        UserDefaults.standard.set(lists, forKey: Self.key)
    }
}

/// An app as the sidebar lists it: installed, running (it has a window), or both.
struct SidebarApp: Identifiable, Hashable {
    var id: String { bundleID }
    let bundleID: String
    let name: String
    let running: Bool
}

extension StreamClient {
    /// Every app the sidebar lists: the installed ones, and any running app the installed list lacks,
    /// A to Z.
    var sidebarApps: [SidebarApp] {
        let running = Set(windows.map(\.bundleID))
        var seen = Set<String>()
        var list: [SidebarApp] = []
        for app in apps where seen.insert(app.bundleID).inserted {
            list.append(SidebarApp(bundleID: app.bundleID, name: app.name, running: running.contains(app.bundleID)))
        }
        for window in windows where seen.insert(window.bundleID).inserted {
            list.append(SidebarApp(bundleID: window.bundleID, name: window.appName, running: true))
        }
        return list.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    /// An app's next window each time (the first, then round), or a launch when it has none.
    func open(_ app: SidebarApp) {
        let own = windows.filter { $0.bundleID == app.bundleID }
        guard !own.isEmpty else { launch(bundleID: app.bundleID); return }
        var target = own[0]
        if case .window(let id) = active, let i = own.firstIndex(where: { $0.id == id }) {
            target = own[(i + 1) % own.count]
        }
        select(.window(target.id))
    }
}

private enum SidebarItem: Hashable {
    case desktop(Int)
    case window(UInt32)
    case app(String)
}

struct AppSidebar: View {
    @ObservedObject var client: StreamClient
    let model: StreamScreenModel
    private let favourites = FavouritesStore.shared
    @Environment(\.openWindow) private var openWindow
    @State private var search = ""
    /// The app row clicked: lit, with its Open button and menu. Clicking it only picks it; Open opens it.
    @State private var pickedApp: String?
    /// Which sections are open, remembered here. Apps starts closed: it is long.
    @AppStorage("WindowSill.sidebar.windowsOpen") private var windowsOpen = true
    @AppStorage("WindowSill.sidebar.favouritesOpen") private var favouritesOpen = true
    @AppStorage("WindowSill.sidebar.appsOpen") private var appsOpen = false

    private var mac: String { client.macName.isEmpty ? "Mac" : client.macName }

    var body: some View {
        List(selection: selection) {
            Section { macCard }

            if let why = client.lockWhy {
                Section {
                    Label(client.lockView ? LockedMac.viewPanelLine : LockedMac.line(mac: client.macName, why: why),
                          systemImage: why == .otherUser ? "person.2.fill" : "lock.fill")
                        .font(.callout)
                        .foregroundStyle(.secondary)
                }
            }

            // A heading only over several displays: one row named Desktop needs none.
            if desktopStops.count > 1 {
                Section("Desktop") { desktopRows }
            } else {
                Section { desktopRows }
            }

            let windows = client.windows.filter { matches($0.appName) || matches($0.title) }
            if !windows.isEmpty {
                Section("Open Windows", isExpanded: expanded($windowsOpen)) {
                    ForEach(windows) { window in
                        windowRow(window).tag(SidebarItem.window(window.id))
                    }
                }
            }

            let apps = client.sidebarApps
            let favouriteApps = favourites.favourites(on: client.macName)
                .compactMap { id in apps.first { $0.bundleID == id } }
                .filter { matches($0.name) }
            if !favouriteApps.isEmpty {
                Section("Favourites", isExpanded: expanded($favouritesOpen)) {
                    ForEach(favouriteApps) { app in appRow(app) }
                }
            }

            Section("Apps", isExpanded: expanded($appsOpen)) {
                let shown = apps.filter { matches($0.name) }
                if shown.isEmpty {
                    Text(search.isEmpty ? "Waiting for the apps on \(mac)…" : "No apps match.")
                        .foregroundStyle(.secondary)
                } else {
                    ForEach(shown) { app in appRow(app) }
                }
            }
        }
        .listStyle(.sidebar)
        .safeAreaInset(edge: .bottom, spacing: 0) {
            // Backed, so the list scrolls under the row, not through it.
            VStack(spacing: 0) {
                Divider()
                SidebarSettingsButton(mac: mac).padding(.horizontal, 10).padding(.vertical, 8)
            }
            .background(.bar)
        }
        .searchable(text: $search, placement: .sidebar, prompt: "Search \(mac)")
        .onSubmit(of: .search, openFirstMatch)
    }

    // MARK: Selection

    /// What streams, as a row; picking a row streams it.
    private var selection: Binding<SidebarItem?> {
        Binding {
            switch client.active {
            case .none: return nil
            case .window(let id): return .window(id)
            case .desktop: return .desktop(desktopStops.count > 1 ? (client.hostDesktopDisplay ?? 1) : 1)
            }
        } set: { item in
            guard let item else { return }
            switch item {
            case .desktop(let n): model.pickDesktop(n, client: client)
            case .window(let id): client.select(.window(id))
            case .app(let bundleID):
                if let app = client.sidebarApps.first(where: { $0.bundleID == bundleID }) { client.open(app) }
            }
            model.focusPicture += 1
        }
    }

    private func openFirstMatch() {
        if let window = client.windows.first(where: { matches($0.appName) || matches($0.title) }) {
            client.select(.window(window.id))
        } else if let app = client.sidebarApps.first(where: { matches($0.name) }) {
            client.open(app)
        } else {
            return
        }
        search = ""
        model.focusPicture += 1
    }

    /// A section's disclosure: open while searching, so every match shows, else as left.
    private func expanded(_ open: Binding<Bool>) -> Binding<Bool> {
        Binding { search.isEmpty ? open.wrappedValue : true } set: { if search.isEmpty { open.wrappedValue = $0 } }
    }

    private func matches(_ text: String) -> Bool {
        let q = search.trimmingCharacters(in: .whitespaces)
        return q.isEmpty || text.range(of: q, options: [.caseInsensitive, .diacriticInsensitive]) != nil
    }

    // MARK: Rows

    private var macCard: some View {
        Menu {
            SettingsLink { Text("Settings for \(mac)…") }
            Button("Connect to Another Mac in a New Window") { openWindow(id: "session") }
            Divider()
            Button("Disconnect from \(mac)") { client.disconnect() }
        } label: {
            HStack(spacing: 10) {
                Image(systemName: "macmini")
                    .font(.system(size: 17))
                    .frame(width: 34, height: 34)
                VStack(alignment: .leading, spacing: 1) {
                    Text(mac).font(.headline).lineLimit(1).truncationMode(.middle)
                    HStack(spacing: 5) {
                        Circle().fill(.green).frame(width: 7, height: 7)
                        Text(client.remoteRoute == nil ? "Connected" : "Connected remotely")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
                Spacer(minLength: 4)
                Image(systemName: "chevron.up.chevron.down").font(.caption).foregroundStyle(.secondary)
            }
            .padding(8)
            .contentShape(Rectangle())
            .glassSurface(RoundedRectangle(cornerRadius: 12, style: .continuous), interactive: true)
        }
        .menuStyle(.button)
        .buttonStyle(.plain)
        .menuIndicator(.hidden)
        .listRowInsets(EdgeInsets(top: 4, leading: 0, bottom: 4, trailing: 0))
    }

    private var desktopRows: some View {
        ForEach(desktopStops, id: \.n) { stop in
            Label(stop.name, systemImage: "desktopcomputer").tag(SidebarItem.desktop(stop.n))
        }
    }

    private func windowRow(_ window: WindowInfo) -> some View {
        // The app's name under the title only when the title is something else.
        let title = window.title.trimmingCharacters(in: .whitespaces)
        let named = !title.isEmpty && title != window.appName
        return Label {
            VStack(alignment: .leading, spacing: 1) {
                Text(named ? title : window.appName).lineLimit(1).truncationMode(.middle)
                if named {
                    Text(window.appName).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                }
            }
        } icon: {
            AppIcon(image: client.icons[window.bundleID], name: window.appName, size: 20, radius: 5, fontSize: 8)
        }
        .help("\(window.appName): \(window.title)")
        .contextMenu {
            Button("Close Window") { client.command(.close, window: window.id) }
            Button("Minimize Window") { client.command(.minimize, window: window.id) }
            Button("Full Screen") { client.command(.fullScreen, window: window.id) }
            Divider()
            favouriteButton(window.bundleID)
        }
    }

    private func appRow(_ app: SidebarApp) -> some View {
        AppRow(app: app, icon: client.icons[app.bundleID], picked: pickedApp == app.bundleID,
               pick: { pickedApp = app.bundleID },
               open: { client.open(app); model.focusPicture += 1; pickedApp = nil }) {
            appMenu(app)
        }
        .help(app.running ? "Show \(app.name)" : "Open \(app.name)")
        .contextMenu { appMenu(app) }
    }

    /// What the app's right-click menu and its menu button hold.
    @ViewBuilder private func appMenu(_ app: SidebarApp) -> some View {
        Button(app.running ? "Show" : "Open") { client.open(app); model.focusPicture += 1; pickedApp = nil }
        Button("Open in New Window") { popOut(app) }
            .disabled(!client.macInfoSaved || client.macInfo == nil)
        Divider()
        favouriteButton(app.bundleID)
    }

    /// The app in a window of its own: its current window (the one streaming, else its first), or a
    /// launch when it has none.
    private func popOut(_ app: SidebarApp) {
        guard client.macInfoSaved, let macID = client.macInfo?.macID else { return }
        let own = client.windows.filter { $0.bundleID == app.bundleID }
        PopOutRows.leave(from: client, for: macID)
        var target = own.first
        if case .window(let id) = client.active, let w = own.first(where: { $0.id == id }) { target = w }
        if let target {
            openWindow(id: "popout", value: PopOutRequest(macID: macID, window: target))
        } else {
            openWindow(id: "popout", value: PopOutRequest(macID: macID, launching: app))
        }
    }

    private func favouriteButton(_ bundleID: String) -> some View {
        let on = favourites.contains(bundleID, on: client.macName)
        return Button(on ? "Remove from Favourites" : "Add to Favourites") {
            favourites.toggle(bundleID, on: client.macName)
        }
    }

    private struct Stop { let n: Int; let name: String }

    /// One row per display the Mac streams as its Desktop, or one Desktop row.
    private var desktopStops: [Stop] {
        guard let count = client.hostDesktopDisplays, count > 1 else { return [Stop(n: 1, name: "Desktop")] }
        let names = client.hostDesktopDisplayNames
        return (1...count).map { n in
            let name = names.flatMap { $0.count == count ? $0[n - 1] : nil }?
                .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            return Stop(n: n, name: name.isEmpty ? "Display \(n)" : name)
        }
    }
}

/// Settings, pinned to the bottom of the sidebar and drawn as one of its rows: opens the Settings window.
private struct SidebarSettingsButton: View {
    let mac: String
    @State private var hover = false

    var body: some View {
        SettingsLink {
            Label("Settings", systemImage: "gearshape")
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.horizontal, 8)
                .frame(height: 28)
                .background(RoundedRectangle(cornerRadius: 6, style: .continuous)
                    .fill(hover ? Color.primary.opacity(0.08) : .clear))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .foregroundStyle(.primary)
        .onHover { hover = $0 }
        .help("Settings for \(mac) (⌘,)")
    }
}

/// One app in the lists: lit under the pointer, and when clicked lit more, with an Open button and a
/// menu button holding the same items as its right-click menu.
private struct AppRow<MenuItems: View>: View {
    let app: SidebarApp
    let icon: NSImage?
    let picked: Bool
    let pick: () -> Void
    let open: () -> Void
    @ViewBuilder let menu: () -> MenuItems
    @State private var hovering = false

    var body: some View {
        HStack(spacing: 8) {
            AppIcon(image: icon, name: app.name, size: 20, radius: 5, fontSize: 8)
            Text(app.name).lineLimit(1)
            Spacer(minLength: 4)
            if picked {
                // Icon buttons on glass, neutral like the strip's controls.
                Button(action: open) {
                    Image(systemName: "arrow.up.forward.app")
                        .font(.system(size: 12, weight: .medium))
                        .frame(width: 26, height: 22)
                        .glassSurface(Capsule(style: .continuous), interactive: true)
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .help("Open \(app.name)")
                .accessibilityLabel("Open")
                Menu { menu() } label: {
                    Image(systemName: "ellipsis")
                        .font(.system(size: 12, weight: .medium))
                        .frame(width: 22, height: 22)
                        .glassSurface(Circle(), interactive: true)
                        .contentShape(Circle())
                }
                .menuStyle(.button)
                .buttonStyle(.plain)
                .menuIndicator(.hidden)
                .fixedSize()
                .help("More")
                .accessibilityLabel("More")
            } else if app.running {
                Circle().fill(.secondary).frame(width: 5, height: 5).accessibilityLabel("Open")
            }
        }
        .padding(.horizontal, 6)
        .padding(.vertical, 3)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 7, style: .continuous).fill(fill))
        .contentShape(Rectangle())
        .onHover { hovering = $0 }
        .onTapGesture(perform: pick)
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(picked ? .isSelected : [])
        .accessibilityAction(named: "Select", pick)
        .listRowInsets(EdgeInsets(top: 1, leading: 6, bottom: 1, trailing: 6))
    }

    private var fill: Color {
        if picked { return Color.accentColor.opacity(0.22) }
        return hovering ? Color.primary.opacity(0.09) : .clear
    }
}
