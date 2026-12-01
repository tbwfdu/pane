import AppKit
import SwiftUI

/// How a popped-out window gets its own Dock icon: macOS gives each process one, so each pop-out runs as
/// a process of its own, this same executable started with its request. `WindowSillMain` runs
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
        WindowGroup("Window Sill") {
            if let request = PopOutLaunch.request { PopOutWindow(request: request) }
        }
        .defaultSize(width: 900, height: 640)
        .windowToolbarStyle(.unified)
        .commands { CommandGroup(replacing: .newItem) {} }
    }
}
