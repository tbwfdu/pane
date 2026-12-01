import AppKit
import SwiftUI

/// How a popped-out window gets its own Dock icon: macOS gives each process one, so each pop-out runs as
/// a process of its own, this same executable started with its request. `PaneMain` runs
/// `PopOutApp` for such a process and the whole app otherwise.
enum PopOutLaunch {
    static let flag = "-SillPopOut"

    /// The request this process was started with (base64 of its JSON after the flag), nil for a normal launch.
    static let request: PopOutRequest? = {
        let args = CommandLine.arguments
        guard let i = args.firstIndex(of: flag), i + 1 < args.count,
              let data = Data(base64Encoded: args[i + 1]) else { return nil }
        return try? JSONDecoder().decode(PopOutRequest.self, from: data)
    }()

    static func arguments(for request: PopOutRequest) -> [String]? {
        guard let json = try? JSONEncoder().encode(request) else { return nil }
        return [flag, json.base64EncodedString()]
    }
}

/// Starts the pop-out processes, one per Mac window; a window already popped out is brought forward.
@MainActor
final class PopOutLauncher {
    static let shared = PopOutLauncher()
    private var running: [PopOutRequest: Process] = [:]

    func open(_ request: PopOutRequest) {
        if let process = running[request], process.isRunning,
           let app = NSRunningApplication(processIdentifier: process.processIdentifier) {
            app.activate(from: .current, options: [])
            return
        }
        guard let executable = Bundle.main.executableURL, let arguments = PopOutLaunch.arguments(for: request) else { return }
        let process = Process()
        process.executableURL = executable
        process.arguments = arguments
        process.terminationHandler = { [weak self] done in
            DispatchQueue.main.async {
                if self?.running[request] === done { self?.running[request] = nil }
            }
        }
        do {
            try process.run()
            running[request] = process
        } catch {
            NSSound.beep()
        }
    }
}

/// A pop-out process: one window of one Mac and nothing else, quitting when it closes (AppDelegate).
struct PopOutApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var appDelegate

    var body: some Scene {
        WindowGroup("Pane") {
            if let request = PopOutLaunch.request { PopOutWindow(request: request) }
        }
        .defaultSize(width: 900, height: 640)
        .windowToolbarStyle(.unified)
        .commands { CommandGroup(replacing: .newItem) {} }
    }
}

/// A pop-out's Dock icon: the app's own, with the streamed app's icon as a small badge at its lower right, so
/// the Dock says what each pop-out runs.
enum PopOutIcon {
    /// The app's icon as it was before any badge went on it: the bundle's own file, else the icon the
    /// system showed at launch (a bare `swift run` binary has no bundle, so that is a generic one).
    /// Read the first time, here and not in the drawing, which runs after the Dock shows the result.
    private static let base: NSImage = {
        if let url = Bundle.main.url(forResource: "AppIcon", withExtension: "icns"), let image = NSImage(contentsOf: url) {
            return image
        }
        let current = NSApp.applicationIconImage ?? NSImage()
        // A copy drawn now, so it stays what it is whatever is set as the Dock icon later.
        let flat = NSImage(size: NSSize(width: 512, height: 512))
        flat.lockFocus()
        current.draw(in: NSRect(x: 0, y: 0, width: 512, height: 512))
        flat.unlockFocus()
        return flat
    }()

    static func badged(with badge: NSImage) -> NSImage {
        let base = base
        let size = NSSize(width: 512, height: 512)
        return NSImage(size: size, flipped: false) { rect in
            base.draw(in: rect)
            let side = rect.width * 0.42
            let frame = NSRect(x: rect.width * 0.95 - side, y: rect.height * 0.05, width: side, height: side)
            NSGraphicsContext.saveGraphicsState()
            let shadow = NSShadow()
            shadow.shadowOffset = NSSize(width: 0, height: -5)
            shadow.shadowBlurRadius = 12
            shadow.shadowColor = NSColor.black.withAlphaComponent(0.45)
            shadow.set()
            badge.draw(in: frame)
            NSGraphicsContext.restoreGraphicsState()
            return true
        }
    }
}
