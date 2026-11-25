import AppKit
import Foundation
import IOKit.pwr_mgt

// The Mac's counterparts of the iOS client's window-level hubs that StreamClient calls into.
// Each keeps the name and the calls StreamClient makes upstream, so the engine's code reads as it does
// there; what it does is the Mac's.

// MARK: - Display sleep (iOS: auto-lock)

/// Holds this Mac's display awake while a visible window streams and the person used it within
/// `DeviceIdlePolicy.idleLimit` (10 minutes), as the iOS client holds auto-lock off. A Mac left alone
/// still sleeps by its own Energy settings, ten minutes later than it would have. Main thread.
final class DeviceIdleTimer {
    static let shared = DeviceIdleTimer()

    private struct Entry {
        weak var client: StreamClient?
        weak var window: NSWindow?
        var frontSince: Double?
    }
    private var entries: [Entry] = []
    private var observers: [NSObjectProtocol] = []
    private var recheck: Timer?
    private var assertion: IOPMAssertionID = 0
    private(set) var holding = false

    private init() {
        let center = NotificationCenter.default
        for name in [NSWindow.didChangeOcclusionStateNotification, NSWindow.didMiniaturizeNotification,
                     NSWindow.didDeminiaturizeNotification, NSApplication.didHideNotification,
                     NSApplication.didUnhideNotification] {
            observers.append(center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                DispatchQueue.main.async { self?.update() }
            })
        }
    }

    /// A session's stream view moved into `window` (nil: out of every window).
    func session(_ client: StreamClient, window: NSWindow?) {
        let kept = entries.first { $0.client === client }
        entries.removeAll { $0.client == nil || $0.client === client }
        if let window {
            entries.append(Entry(client: client, window: window, frontSince: kept?.window === window ? kept?.frontSince : nil))
        }
        update()
    }

    func used() { if !holding { update() } }

    func update() {
        let now = ProcessInfo.processInfo.systemUptime
        entries.removeAll { $0.client == nil || $0.window == nil }
        var windows: [DeviceIdlePolicy.Window] = []
        for i in entries.indices {
            guard let client = entries[i].client, let window = entries[i].window else { continue }
            let streaming = client.connected && client.active != .none
            let visible = MacWindowState.visible(window)
            if !visible { entries[i].frontSince = nil } else if entries[i].frontSince == nil { entries[i].frontSince = now }
            let used = DeviceIdlePolicy.lastUse(.init(input: client.lastPersonInputAt, control: client.lastActionAt,
                                                      session: client.personSessionAt, front: entries[i].frontSince))
            windows.append(DeviceIdlePolicy.Window(foregroundActive: visible, streaming: streaming, lastUsedAt: used))
        }
        let ends = DeviceIdlePolicy.holdEnds(windows, now: now)
        recheck?.invalidate()
        recheck = nil
        if let ends {
            let timer = Timer(timeInterval: max(ends - now, 0.5), repeats: false) { [weak self] _ in self?.update() }
            RunLoop.main.add(timer, forMode: .common)
            recheck = timer
        }
        let hold = ends != nil
        guard hold != holding else { return }
        holding = hold
        if hold {
            IOPMAssertionCreateWithName(kIOPMAssertionTypePreventUserIdleDisplaySleep as CFString,
                                        IOPMAssertionLevel(kIOPMAssertionLevelOn),
                                        "Window Sill is showing a Mac's picture" as CFString, &assertion)
        } else if assertion != 0 {
            IOPMAssertionRelease(assertion)
            assertion = 0
        }
    }
}

/// Whether a window counts as one the person can see: on screen, not miniaturized, the app not hidden.
/// On a Mac the picture is watched while another app is active, so activation is not required.
enum MacWindowState {
    static func visible(_ window: NSWindow?) -> Bool {
        guard let window else { return NSApp?.isActive == true }
        return window.isVisible && !window.isMiniaturized && !(NSApp?.isHidden ?? false)
            && window.occlusionState.contains(.visible)
    }
}

// MARK: - Picture in Picture (iOS #291)

/// iOS's Picture in Picture takes the picture along when the person leaves Sill. A Mac app is never sent
/// to the background, and its window can simply be made small and kept above every other (Window ›
/// Float on Top), so the iOS behavior is not offered: `supported` is false, and the policy's session
/// never qualifies. Kept so StreamClient's calls read as upstream has them.
final class PictureInPicture {
    enum EndReason { case sessionEnded, deviceLocked, backInFront, pausedTooLong, switchedOff }
    static let supported = false
    init(client: StreamClient) {}
    var state: PictureInPicturePolicy.State { .off }
    func end(_ reason: EndReason, why: String) {}
}

final class PictureInPictureHub {
    static let shared = PictureInPictureHub()
    func update() {}
    func used(_ client: StreamClient) {}
}

// MARK: - The Mac's menus (iOS: the iPad's menu bar)

/// The streamed app's menus, as this Mac's own menu bar shows them (App/RemoteMenuBar). The engine tells
/// the hub when a session's menus change; the menu bar rebuilds from the key window's session.
final class MacMenuHub {
    static let shared = MacMenuHub()
    static let changed = Notification.Name("WindowSill.macMenusChanged")
    func menusChanged(_ client: StreamClient) {
        NotificationCenter.default.post(name: Self.changed, object: client)
    }
}

// MARK: - The tour's session (iOS: TourPolicy)

/// What StreamClient keeps of the automatic tour across a reconnect. The Mac's tour (App/WelcomeTour)
/// shows once per install and after an update that adds controls; it needs nothing of the iOS layouts.
enum TourLayout: String, Hashable { case landscape, portrait, phone }

struct TourSession: Equatable {
    var decided = false
    var offered: Set<TourLayout> = []
    var running = false
}

enum TourPolicy {
    static func nextSession(after last: TourSession, reconnected: Bool) -> TourSession {
        reconnected ? TourSession(decided: last.decided, offered: last.offered, running: false) : TourSession()
    }
}
