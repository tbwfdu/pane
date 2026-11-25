// swift-tools-version:5.9
import PackageDescription

// Window Sill: a native macOS client for the Sill host (github.com/Saffsanity/sill).
// The wire protocol is Sill's own StreamProtocol library, pinned to one upstream commit so the
// client stays wire-identical to the host it talks to. Bump the revision to follow the host.
let package = Package(
    name: "WindowSill",
    platforms: [.macOS(.v14)],
    products: [
        .executable(name: "WindowSill", targets: ["WindowSill"]),
    ],
    dependencies: [
        .package(url: "https://github.com/Saffsanity/sill.git",
                 revision: "c33d1057bd8886fe088741b557dfcaa4a1d194b6"),
    ],
    targets: [
        // One module, two folders:
        // - Engine/: discovery, pairing, the session, decode, audio and every pure policy, ported from
        //   Sill's iOS client (Apache 2.0, see NOTICE), with AppKit standing in for UIKit.
        // - App/: the Mac app's windows, menus, the stream view and native mouse and keyboard input.
        .executableTarget(
            name: "WindowSill",
            dependencies: [.product(name: "StreamProtocol", package: "sill")]
        ),
        .testTarget(
            name: "WindowSillTests",
            dependencies: ["WindowSill", .product(name: "StreamProtocol", package: "sill")]
        ),
    ]
)
