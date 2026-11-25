# Window Sill for Windows

A native Windows 11 client for [Sill](https://github.com/Saffsanity/sill), built with WinUI 3 on the
Windows App SDK. It is the Windows counterpart of the Mac app in this repository: it shows any window
from a Mac, or its whole desktop, in a window on this PC, and sends your mouse, wheel and keyboard
back. It talks to the existing **Sill for Mac** host, unchanged, over Sill's own protocol, and pairs
and connects as Sill for iPhone and iPad do.

## Status

Draft, first pass. Built, not run against a real Mac.

- **Verified here:** `WindowSill.Core` (the protocol, pairing, TLS setup, the session, the connector
  and the pure policies) builds, and its 50 tests pass. They include the pairing vectors from Sill's
  `docs/remote-access-plan.md` (PBKDF2 key, both proofs, Mac ID, recognition tag), Swift Codable's
  JSON shapes as Sill's own `sillclient.py` writes them, an HEVC SPS parser checked against
  libx265 output, and a full session against a loopback stand-in for a Sill host (hello first,
  catalog, settings, keyframe, input order, settings tokens, ping and stats, goodbye).
- **Compiled, not run:** every C# file of the app compiles against the real Windows App SDK 1.8 and
  CommunityToolkit.Mvvm references (checked on macOS with stand-ins for the XAML compiler's output).
- **Not verified:** the XAML (it is well-formed and its handlers exist, but only the Windows XAML
  compiler checks bindings and controls), the TLS 1.3 handshake with a real Sill host (.NET on macOS
  has no TLS 1.3), Bonjour discovery, the HEVC decoder path and input on a real PC.
  `.github/workflows/windows.yml` builds the app on a Windows runner.

## Build

On Windows 11 with the .NET 10 SDK:

```
dotnet test windows/tests/WindowSill.Core.Tests
```

```
dotnet publish windows/src/WindowSill.App -c Release -p:Platform=x64 -r win-x64 -o out
```

Run `out\WindowSill.exe`. The app is unpackaged and self-contained: no installer and no Windows App
SDK runtime to install. Use `-p:Platform=ARM64 -r win-arm64` for Arm PCs. Visual Studio 2022 or
later with the WinUI workload opens `windows/WindowSill.slnx`.

The core alone builds and tests on macOS and Linux too.

**HEVC.** Sill streams HEVC. Many PCs have a decoder already; otherwise install *HEVC Video
Extensions* from the Microsoft Store. The connect screen says so when it finds none.

## Using it

1. On the Mac, open Sill for Mac. Its tile appears on Window Sill's connect screen (Bonjour).
2. Click it. The first time, the Mac shows a 12-digit code; type it in Window Sill.
3. From afar (a VPN, or the internet with Remote Access on): **Add a Mac** takes the address and
   code Sill's Remote Access settings show, or paste a `sill://pair` link.

Each window is its own session: Ctrl+Alt+Shift+N opens another, for a second Mac or a second
window of one Mac.

## What maps to what

| Window Sill for Mac | Window Sill for Windows |
| --- | --- |
| Mouse and trackpad, with scroll phases | Mouse and wheel (wheel notches go as plain scrolls); touch and pen click |
| Keyboard by HID usage, key repeat, input methods | The same, from Windows virtual keys. **Ctrl is ⌘** by default (Ctrl+C copies on the Mac), the Windows key is ⌃, Alt is ⌥; or *As labelled* for a Mac keyboard |
| ⌃⌥⌘ shortcuts stay Window Sill's | Ctrl+Alt+Shift shortcuts and F11 stay Window Sill's; Alt+F4, Alt+Tab, Ctrl+Alt+Del and Win+L stay Windows' |
| (macOS keeps nothing from the Mac keyboard) | The Windows key reaches the Mac through a low-level hook, only while the picture has the keyboard (Settings › This PC) |
| Window strip, sidebar, Desktop first, apps | Same: strip above the picture, sidebar with search, open windows, all apps; right-click a window for Close, Minimize, Full Screen |
| The app's menus in the menu bar | The streamed app's menus as a menu row above the picture, fetched when opened; shortcuts shown as the Mac draws them |
| Aa text size | Aa in the strip (Off, 0.5× to 1.5×), remembered per Mac |
| Clipboard both ways, Paste | Same: the Mac's copies come to this PC; this PC's clipboard goes only on Paste, then ⌘V once the Mac has it |
| Mac's sound (beta) | **Not yet**: the Mac sends AAC-ELD, which Windows' decoders don't play, so this PC lists no codec and the Mac sends no sound |
| Trackpad gestures menu | More › Trackpad gestures |
| Pinch to zoom | Not yet |
| Float on Top, full screen | More › Float on top; F11 or Ctrl+Alt+Shift+F |
| Settings window | A Settings window: the Mac's settings, then This PC's |
| Locked Mac, off-console view, goodbyes, link warnings | Same words |
| Discovery: network, cable, Direct Wireless, Remote Access, move home | Network (Bonjour through Windows' DNS-SD) and Remote Access (a saved Mac's addresses); no cable, Direct Wireless or moving a session between paths |
| Display sleep held off | Same (Settings › This PC) |
| Keychain | The device key, sealed with DPAPI to this Windows user, in `%LocalAppData%\WindowSill` |

## Design

The UI follows Windows 11's Fluent design and the [Windows Community Toolkit](https://learn.microsoft.com/dotnet/communitytoolkit/windows/)
guidance:

- **Settings** use `SettingsCard` and `SettingsExpander` (CommunityToolkit.WinUI.Controls.SettingsControls)
  in the toolkit's documented page layout: `ScrollViewer` › `Grid` › `StackPanel` with `MaxWidth="1000"`
  and `Spacing="{StaticResource SettingsCardSpacing}"` (4), section headers in
  `SettingsSectionHeaderTextBlockStyle` (`BodyStrongTextBlockStyle`, margin `1,30,0,6`), and the
  entrance and reposition transitions. The `Grid` around the `StackPanel` is the toolkit's
  workaround for the expander's glitch under a `MaxWidth`.
- **Two-way choices** (frame rate, resolution, keyboard layout) use `Segmented`.
- **Icons** in cards use the toolkit's `{ui:FontIcon}` markup extension with Segoe Fluent Icons.
- **MVVM** uses CommunityToolkit.Mvvm's source generators (`[ObservableProperty]` partial
  properties, `[RelayCommand]`), and views bind with compiled `x:Bind`.
- Mica backdrop, a tall extended title bar, card brushes and corner radii from the theme, and
  `InfoBar` for status and problems.

## Layout

- `src/WindowSill.Core/`: platform-neutral .NET.
  - `Wire/`: the 14-byte framed messages, every payload, Swift Codable's enum shapes.
  - `Pairing/`: the code, PBKDF2 and HMAC proofs, the recognition tag, the pairing link, SPKI
    fingerprints and the Mac ID.
  - `Identity/`: this PC's P-256 key and self-signed certificate.
  - `Net/`: TLS 1.3 with the Mac's key pinned and ALPN `sill/1` or `sill-pair/1`; the pairing exchange.
  - `Session/`: the session, the connector (clicks, the ask, pairing, saved Macs, the reconnect)
    and the dial table.
  - `Input/`, `Video/`, `Text/`: keys to HID usages, pointer math, HEVC to Annex B and the SPS
    size, and the text rules (SafeText, the address parser, goodbyes, Aa, the locked Mac).
- `src/WindowSill.App/`: the WinUI 3 app (views, view models, Bonjour, the video pipeline, the
  keyboard hook, DPAPI).
- `tests/WindowSill.Core.Tests/`: xUnit.

To follow a newer host, port changes in Sill's `Sources/StreamProtocol/` to `WindowSill.Core`; the
compatibility rules (additive fields, unknown kinds skipped) keep an older client working meanwhile.

## License

Apache License 2.0. Window Sill includes code from Sill, Copyright 2026 Noah Saffer; see `NOTICE`.
