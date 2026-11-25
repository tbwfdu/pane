import AppKit
import Foundation

// macOS stand-ins for the handful of UIKit names Sill's iOS client engine reads.
//
// The engine (StreamClient and its extensions, the pure policies) is ported from Sill's iOS client
// with as few edits as possible, so later upstream changes merge by diff. Instead of rewriting each
// call site, the UIKit names it touches are defined here with their Mac meaning. Only what the
// engine uses is here; the Mac's own UI is AppKit and SwiftUI and never reaches for these.

typealias UIImage = NSImage

extension NSImage {
    /// UIImage(cgImage:scale:orientation:): the picture at `scale` points per pixel.
    convenience init(cgImage: CGImage, scale: CGFloat, orientation: UIImageOrientationShim) {
        let s = max(scale, 1)
        self.init(cgImage: cgImage, size: NSSize(width: CGFloat(cgImage.width) / s, height: CGFloat(cgImage.height) / s))
    }

    /// UIImage.pngData(): PNG bytes of the image's best representation.
    func pngData() -> Data? {
        guard let cg = cgImage(forProposedRect: nil, context: nil, hints: nil) else { return nil }
        return NSBitmapImageRep(cgImage: cg).representation(using: .png, properties: [:])
    }

    /// UIImage.jpegData(compressionQuality:).
    func jpegData(compressionQuality: CGFloat) -> Data? {
        guard let cg = cgImage(forProposedRect: nil, context: nil, hints: nil) else { return nil }
        return NSBitmapImageRep(cgImage: cg).representation(using: .jpeg, properties: [.compressionFactor: compressionQuality])
    }

    /// UIImage.cgImage.
    var cgImage: CGImage? { cgImage(forProposedRect: nil, context: nil, hints: nil) }
}

enum UIImageOrientationShim { case up }

/// The app's state as the engine asks UIApplication for it. A Mac app is never "in the background"
/// the way an iOS app is: it keeps running and its windows stay visible while another app is active.
/// Window Sill posts `didEnterBackgroundNotification` only when every stream window is hidden
/// (miniaturized, or the app hidden), so the engine stops decoding what nobody can see.
enum UIApplication {
    enum State { case active, inactive, background }

    static let didEnterBackgroundNotification = Notification.Name("WindowSill.didEnterBackground")
    static let willEnterForegroundNotification = Notification.Name("WindowSill.willEnterForeground")
    static let didBecomeActiveNotification = NSApplication.didBecomeActiveNotification
    static let willResignActiveNotification = NSApplication.willResignActiveNotification

    struct Shared {
        var applicationState: State {
            if AppVisibility.hidden { return .background }
            return NSApp?.isActive == true ? .active : .inactive
        }
    }
    static var shared: Shared { Shared() }
}

/// Whether every window that shows a picture is out of sight. Set by the app; main thread.
enum AppVisibility {
    static var hidden = false {
        didSet {
            guard hidden != oldValue else { return }
            NotificationCenter.default.post(name: hidden ? UIApplication.didEnterBackgroundNotification
                                                          : UIApplication.willEnterForegroundNotification, object: nil)
        }
    }
}

/// UIScene's activation notifications. A Mac app's windows are not scenes; the app's own
/// activation notifications carry the same meaning, so these are names no one posts.
enum UIScene {
    static let didActivateNotification = Notification.Name("WindowSill.sceneDidActivate")
    static let willDeactivateNotification = Notification.Name("WindowSill.sceneWillDeactivate")
}

/// The device as the engine describes it to the Mac: its name in the hello and the pairing request,
/// and its idiom. A Mac client is neither phone nor pad.
struct UIDevice {
    enum Idiom { case phone, pad, mac }
    static let current = UIDevice()
    var name: String { Host.current().localizedName ?? ProcessInfo.processInfo.hostName }
    var userInterfaceIdiom: Idiom { .mac }
}

/// The system pasteboard, as the engine reads and writes UIPasteboard: text only, and a change count.
struct UIPasteboard {
    static let general = UIPasteboard()
    private var board: NSPasteboard { .general }
    var changeCount: Int { board.changeCount }
    var hasStrings: Bool { board.availableType(from: [.string]) != nil }
    enum OptionsKey { case localOnly, expirationDate }
    /// UIPasteboard.setItems(_:options:): the text item is written; macOS has no local-only or
    /// expiring pasteboard items, so the options are not kept.
    func setItems(_ items: [[String: Any]], options: [OptionsKey: Any] = [:]) {
        board.clearContents()
        for item in items {
            if let text = item.values.first(where: { $0 is String }) as? String { board.setString(text, forType: .string) }
        }
    }
    var string: String? {
        get { board.string(forType: .string) }
        nonmutating set {
            board.clearContents()
            if let newValue { board.setString(newValue, forType: .string) }
        }
    }
}

/// VoiceOver announcements and status.
enum UIAccessibility {
    enum Notification { case announcement }
    static let voiceOverStatusDidChangeNotification = Foundation.Notification.Name("WindowSill.voiceOverStatusDidChange")
    static var isVoiceOverRunning: Bool { NSWorkspace.shared.isVoiceOverEnabled }
    static func post(notification: Notification, argument: Any?) {
        guard let text = argument as? String, let window = NSApp?.mainWindow ?? NSApp?.keyWindow else { return }
        NSAccessibility.post(element: window, notification: .announcementRequested,
                             userInfo: [.announcement: text, .priority: NSAccessibilityPriorityLevel.high.rawValue])
    }
}

/// Haptics: a Mac has none worth sending for a clipboard note. Kept so the call sites stay as upstream has them.
struct UINotificationFeedbackGenerator {
    enum FeedbackType { case success, warning, error }
    func notificationOccurred(_ type: FeedbackType) {}
}
