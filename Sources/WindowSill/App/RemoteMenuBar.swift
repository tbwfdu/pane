import AppKit
import StreamProtocol

/// The streamed app's menus in this Mac's own menu bar: one menu named for the app (the Mac's menus
/// under it, each read from the Mac as it opens), placed before Window. Ported in spirit from Sill's
/// iOS client, which puts them in the iPad's menu bar (MacMenuElements.swift, SillAppDelegate.swift).
/// The Menus button in the bar pops up the same menus. Main thread.
final class RemoteMenuBar: NSObject {
    static let shared = RemoteMenuBar()
    private var item: NSMenuItem?
    private var observers: [NSObjectProtocol] = []

    func start() {
        let center = NotificationCenter.default
        for name in [MacMenuHub.changed, NSWindow.didBecomeKeyNotification, NSWindow.didBecomeMainNotification] {
            observers.append(center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                self?.rebuild()
            })
        }
        rebuild()
    }

    /// The key window's session's menus, or none.
    func rebuild() {
        guard let main = NSApp.mainMenu else { return }
        if let item, main.items.contains(item) { main.removeItem(item) }
        item = nil
        guard let client = SessionRegistry.shared.focused, client.connected, client.menus.hasMenus else { return }
        let menu = topMenu(for: client)
        let item = NSMenuItem(title: menu.title, action: nil, keyEquivalent: "")
        item.submenu = menu
        let windowIndex = main.items.firstIndex { $0.submenu === NSApp.windowsMenu } ?? max(0, main.items.count - 1)
        main.insertItem(item, at: windowIndex)
        self.item = item
    }

    /// The app button: the same menus, popped up under `button` (its frame in the key window's content,
    /// SwiftUI's global space: top-left origin), left edges aligned; under the pointer without one.
    func popUpMenus(for client: StreamClient, under button: CGRect = .zero) {
        let menu = topMenu(for: client)
        guard button != .zero, let window = NSApp.keyWindow, let content = window.contentView else {
            menu.popUp(positioning: nil, at: NSEvent.mouseLocation, in: nil)
            return
        }
        let gap: CGFloat = 4
        let inContent = NSPoint(x: button.minX,
                                y: content.isFlipped ? button.maxY + gap : content.bounds.height - button.maxY - gap)
        menu.popUp(positioning: nil, at: inContent, in: content)
    }

    private func topMenu(for client: StreamClient) -> NSMenu {
        let state = client.menus
        let menu = NSMenu(title: state.app ?? "Mac")
        menu.autoenablesItems = false
        if let note = state.note { menu.addItem(Self.note(note)) }
        guard let version = state.version else { return menu }
        if state.note != nil, !state.menus.isEmpty { menu.addItem(.separator()) }
        for row in state.menus {
            guard row.id != nil else { continue }
            let item = NSMenuItem(title: row.title, action: nil, keyEquivalent: "")
            item.isEnabled = row.enabled && !state.stale
            if item.isEnabled { item.submenu = LazyMenu(row: row, topLevelVersion: version, client: client) }
            menu.addItem(item)
        }
        return menu
    }

    static func note(_ text: String) -> NSMenuItem {
        let item = NSMenuItem(title: text, action: nil, keyEquivalent: "")
        item.isEnabled = false
        return item
    }
}

/// One of the Mac's menus, fetched each time it opens (kind 27): "Loading…" until its items come, then
/// the items, chosen through kind 25. Submenus are lazy menus of their own.
private final class LazyMenu: NSMenu, NSMenuDelegate {
    private let row: MacMenuState.Row
    private let topLevelVersion: Int?
    private weak var client: StreamClient?
    private var generation = 0

    init(row: MacMenuState.Row, topLevelVersion: Int?, client: StreamClient) {
        self.row = row
        self.topLevelVersion = topLevelVersion
        self.client = client
        super.init(title: row.title)
        autoenablesItems = false
        delegate = self
        addItem(RemoteMenuBar.note("Loading…"))
    }
    required init(coder: NSCoder) { fatalError() }

    func menuWillOpen(_ menu: NSMenu) {
        generation += 1
        let asked = generation
        guard let client else { fill(.message(MacMenuState.notConnected)); return }
        let done: (MacMenuState.Content) -> Void = { [weak self] content in
            guard let self, self.generation == asked else { return }
            self.fill(content)
        }
        if let version = topLevelVersion, let id = row.id {
            client.fetchTopMenu(id: id, title: row.title, builtVersion: version, completion: done)
        } else {
            client.fetchMenu(row, completion: done)
        }
    }

    func menuDidClose(_ menu: NSMenu) {
        generation += 1
        removeAllItems()
        addItem(RemoteMenuBar.note("Loading…"))
    }

    private func fill(_ content: MacMenuState.Content) {
        removeAllItems()
        switch content {
        case .message(let text):
            addItem(RemoteMenuBar.note(text))
        case .sections(let sections, _):
            for (i, section) in sections.enumerated() {
                if i > 0 { addItem(.separator()) }
                for row in section { addItem(item(for: row)) }
            }
        }
    }

    private func item(for row: MacMenuState.Row) -> NSMenuItem {
        switch row.kind {
        case .note:
            return RemoteMenuBar.note(row.title)
        case .submenu:
            let item = NSMenuItem(title: row.title, action: nil, keyEquivalent: "")
            item.isEnabled = row.enabled && row.id != nil
            if item.isEnabled, let client { item.submenu = LazyMenu(row: row, topLevelVersion: nil, client: client) }
            return item
        case .item:
            let item = PressItem(row: row, client: client)
            item.isEnabled = row.enabled
            switch row.mark {
            case .off: item.state = .off
            case .on: item.state = .on
            case .mixed: item.state = .mixed
            }
            // The Mac's shortcut, shown beside the title but never bound here: pressing it in the picture
            // already sends it to the Mac.
            if let key = row.key {
                let title = NSMutableAttributedString(string: row.title)
                title.append(NSAttributedString(string: "    " + key, attributes: [.foregroundColor: NSColor.secondaryLabelColor]))
                item.attributedTitle = title
            }
            return item
        }
    }
}

private final class PressItem: NSMenuItem {
    private let row: MacMenuState.Row
    private weak var client: StreamClient?

    init(row: MacMenuState.Row, client: StreamClient?) {
        self.row = row
        self.client = client
        super.init(title: row.title, action: #selector(press), keyEquivalent: "")
        target = self
    }
    required init(coder: NSCoder) { fatalError() }

    @objc private func press() { client?.pressMenuItem(row) }
}
