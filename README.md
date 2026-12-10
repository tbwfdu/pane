# Pane

A native macOS client for [Sill](https://github.com/Saffsanity/sill). It shows any window from
another Mac, or its whole desktop, in a window on this Mac, and sends your mouse, trackpad and
keyboard back. It talks to the existing **Sill for Mac** host, unchanged, over Sill's own protocol
(pinned as a Swift package dependency), so it pairs and connects exactly like Sill for iPhone and iPad.

**Windows:** a WinUI 3 client for Windows 11 is in [`windows/`](windows/README.md).

## Status

The Mac client has been run against a real Sill for Mac host and works well. Version 0.1.0 is
released as a signed and notarised app: download it from the Releases page.

The Windows client in [`windows/`](windows/README.md) is still a draft. It is built, but has not yet
been run against a real Mac.

## Build

You need Xcode (Swift 6 toolchain) and macOS 14 or later.

```
swift package resolve
```

```
Scripts/make-app.sh --open
```

`make-app.sh` builds `.build/Pane.app`, signs it with your Apple Development identity if you
have one (ad hoc otherwise), and with `--install` copies it to /Applications. `Scripts/release.sh`
builds the signed and notarised zip for a release (it needs a Developer ID identity and a notarytool profile). The app icon is drawn in code
(`Packaging/Icon/make-icon.swift`); `Scripts/make-icon.sh` redraws it and rebuilds `Packaging/AppIcon.icns`. `swift test` runs the
unit tests.

The bundle identifier in `Packaging/Info.plist` is a placeholder (`com.example.windowsill`): set
your own before signing for distribution.

On first launch macOS asks for **Local Network** access, which discovery needs. The device key lives in
your login keychain. An ad hoc build gets a new signature on every build, so the keychain may ask
again for access to it.

## Screenshots

Connect to a Mac: Macs on the network that run the Sill host appear here.

<img src="docs/screenshots/001-connect-tiles.png" width="700" alt="Pane connect screen">

The same list in list view, and the Add a Mac sheet for pairing with an address and code.

<img src="docs/screenshots/002-connect-list.png" width="520" alt="Pane connect screen, list view">
<img src="docs/screenshots/003-add-a-mac.png" width="520" alt="Pane Add a Mac sheet">

(The screenshots use example values only.)

## Using it

1. On the host Mac, open Sill for Mac.
2. Its tile appears in Pane's connect screen (Bonjour). Click it.
3. The first time, the host shows a 12-digit code: type it in Pane. A `sill://pair` link
   also works, opened or pasted.

Each window is its own session (File › New Window for a second Mac or a second window of one Mac).

## What maps to what

| Sill for iPhone and iPad | Pane |
| --- | --- |
| Touch, Pencil, on-screen trackpad | This Mac's mouse and trackpad, with real scroll phases and momentum |
| Hardware keyboard (HID usages, key repeat, input methods) | This Mac's keyboard, the same way; ⌘ shortcuts go to the host, ⌃⌥⌘ shortcuts stay Pane's (Mac › Send ⌘ Shortcuts to Mac) |
| Window strip, hold for traffic lights, drag to reorder | Same strip; lights on hover, right-click menu, drag to reorder |
| Apps drawer, Desktop (multi-display stepping), Aa text size | A searchable sidebar of the Desktop, open windows, favourite apps (this Mac's own, per host) and every app; Desktop always first in the window strip; the streamed app's menus and Aa as one glass button at the strip's right end, right above the stream; Settings pinned to the bottom of the sidebar opens the Settings window |
| Mac menus in the iPad menu bar or behind Menus | The app's menus in this Mac's menu bar, under the app's name, and behind Menus |
| Three-finger gestures | Mac › Trackpad Gestures (macOS keeps three-finger swipes for itself) |
| Pinch to zoom the picture | Trackpad pinch, smart zoom, View › Zoom In/Out/Actual Size |
| Settings panel | A Settings window (⌘,, or Settings at the bottom of the sidebar) for the session used last: all host settings, This Mac's own switches |
| Clipboard both ways, Paste chip | Same; Pane never reads this Mac's clipboard until you click Paste |
| Mac's sound (beta) | Plays on this Mac's default output, following device changes |
| Auto-lock held off while streaming | Display sleep held off while a visible window streams |
| Picture in Picture | View › Float on Top |
| Camera QR scan | Type the code, or open the `sill://` link |
| Locked Mac, off-console view, link warnings, notices | Same |
| Discovery: network, cable, Direct Wireless, Remote Access, move home | Same engine |
| First-run tour | A short Mac tour (Stream › Take the Tour) |

Not carried over: iPhone portrait and iPhone Duo layouts, the key row, edge-swipe full screen and
shake (macOS has native full screen), and the iOS simulator harness.

## Layout

- `Sources/Pane/Engine/`: the client engine (discovery, pairing, TLS, the session, HEVC decode,
  audio, clipboard, menus and the pure policies), ported from Sill's `iOSClient/` with minimal edits so
  upstream changes merge by diff. `PlatformShims.swift` gives the UIKit names it uses their Mac meaning;
  `MacAudioRoute.swift` replaces AVAudioSession; `MacEngineSupport.swift` has the Mac's display-sleep
  hold and its counterparts of the iOS window hubs.
- `Sources/Pane/App/`: the Mac app. `PaneApp.swift` (scenes and session registry),
  `Connect/` (connect screen, Add a Mac, pairing), `Stream/` (stream screen, `StreamInputView`),
  `Settings/`, `RemoteMenuBar.swift`, `SessionCommands.swift`, `WelcomeTour.swift`.
- `Packaging/`: Info.plist (Bonjour `_sill._tcp`, `sill://` scheme) and entitlements.

To follow a newer host, bump the `revision` of the `sill` package in `Package.swift`, and port any
change to `iOSClient/` files that `Engine/` mirrors.

## License

Apache License 2.0. Pane includes code from Sill, Copyright 2026 Noah Saffer; see `NOTICE`.
