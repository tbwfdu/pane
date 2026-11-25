// Ported from Sill's iOS client HostSettingsPanel.swift (Apache-2.0), with macOS changes: a grouped
// Form in a trailing inspector instead of a floating iOS panel, "This Mac" in place of "This iPad",
// and no rows for what a Mac client does not have (Picture in Picture, Larger Picture, Full Screen,
// Shake to Show Controls, Three-Finger Gestures). DEBUG harness code (scroll targets, launch
// arguments) is left out.

import SwiftUI
import AppKit
import StreamProtocol

/// The Settings panel: the Mac's streaming settings, changed from here the way the Sill menu on the
/// Mac changes them (one change, one apply, at most one short restart; Sill.app saves them).
///
/// Every control shows `client.settings.displayed` (the Mac's value with this device's unanswered
/// pick over it) and sends through `client.changeSettings`, one field per control, from its action
/// only. Errors show inline, never in alerts. After the Mac's settings comes this Mac's own group,
/// whose switches are preferences here and send nothing to the host (Share Clipboard and Paste on
/// ‹Mac› Right Away, Mute, Reverse Scrolling), then Disconnect,
/// and last this app's version.
///
/// The caller sets the width (about 340 to 380 pt) and puts it in a trailing inspector or sidebar.
struct HostSettingsPanel: View {
    @ObservedObject var client: StreamClient
    /// Done, Esc or Command-period.
    let close: () -> Void
    /// The header's Done: none in a window of its own, which closes as any window does.
    var showsDone = true
    /// Pair This Mac…: the stream screen puts the panel away and shows the pairing overlay.
    var pairThisDevice: () -> Void = {}
    /// Take the Tour: the stream screen puts the panel away and shows the tour.
    var takeTour: () -> Void = {}

    /// Two seconds on this connection and still no state: the host runs a Sill without settings.
    @State private var olderMac = false
    /// Bumped when Low Power Mode toggles, so the frame rate note is read again.
    @State private var powerState = 0
    /// This Mac's switch for Reverse Scrolling: off unless turned on, never sent.
    @AppStorage(StreamClient.reverseScrollKey) private var reverseScroll = false
    /// This Mac's switch for the clipboard: on unless turned off, read by StreamClient+Clipboard at
    /// each decision; a change subscribes or stops at once.
    @AppStorage(StreamClient.clipboardKey) private var clipboardOn = true
    /// Paste on ‹Mac› Right Away (ClipboardPolicy.pastesOnReceipt): on unless turned off, read by
    /// StreamClient+Clipboard at each receipt, never sent.
    @AppStorage(StreamClient.pasteRightAwayKey) private var pasteRightAway = true
    /// The press before a thumbnail's window controls show (ThumbnailHold), never sent. Read for its
    /// changes; the length through `ThumbnailHold.seconds(stored:)`.
    @AppStorage(ThumbnailHold.key) private var storedThumbnailHold = ThumbnailHold.standard
    private var thumbnailHold: Double {
        _ = storedThumbnailHold
        return ThumbnailHold.seconds(stored: UserDefaults.standard.object(forKey: ThumbnailHold.key))
    }

    /// The word this panel's copy uses for the device it runs on.
    private let device = "Mac"
    /// The streaming Mac, as the copy names it.
    private var mac: String { client.macName.isEmpty ? "the host Mac" : client.macName }

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            Form {
                hostSections
                thisMacSections
                disconnectSection
                versionSection
            }
            .formStyle(.grouped)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        // A refused change: the control has already gone back to the host's value, and the reason
        // is in the footer or the note.
        .onChange(of: client.settingsRefusals) { _, _ in
            AccessibilityNotification.Announcement("\(mac) kept its setting").post()
            NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
        }
        .onChange(of: client.settingsProblem) { _, problem in
            if let problem { AccessibilityNotification.Announcement(problem).post() }
        }
        .task(id: client.connectedAt) {
            olderMac = false
            let elapsed = client.connectedAt.map { Date().timeIntervalSince($0) } ?? 0
            if elapsed < 2 { try? await Task.sleep(for: .seconds(2 - elapsed)) }
            if !Task.isCancelled { olderMac = true }
        }
        .onReceive(NotificationCenter.default.publisher(for: .NSProcessInfoPowerStateDidChange).receive(on: RunLoop.main)) { _ in
            powerState += 1
        }
    }

    // MARK: Header

    private var header: some View {
        HStack(alignment: .firstTextBaseline, spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                Text(client.macName.isEmpty ? "Mac" : client.macName)
                    .font(.headline)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .accessibilityAddTraits(.isHeader)
                if let state = client.settings.host {
                    VStack(alignment: .leading, spacing: 1) {
                        Text(Self.readout(state.stream, route: client.route))
                            .fixedSize(horizontal: false, vertical: true)
                        if state.stream?.onVirtualDisplay == true {
                            Text("On the virtual display")
                        }
                        if let r = remoteRoute {
                            Text("Connected \(r.phrase.replacingOccurrences(of: " ", with: "\u{00A0}"))\u{00A0}· \(Self.rttText(client.linkStats))")
                                .fixedSize(horizontal: false, vertical: true)
                        }
                        if let line = AwayCopy.headerLine(state.away) {
                            Text(line.text)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .font(.footnote.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(Self.spokenReadout(state.stream, route: client.route, remote: remoteRoute,
                                                           rttMs: client.linkStats?.rtt?.median)
                                        + (AwayCopy.headerLine(state.away)?.spoken ?? ""))
                }
                // A locked Mac's lists have no windows while it shows nothing of itself: why.
                if let why = client.lockWhy {
                    Text(client.lockView ? LockedMac.viewPanelLine : LockedMac.line(mac: client.macName, why: why))
                        .font(.footnote)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(.top, 2)
                }
            }
            Spacer(minLength: 8)
            if showsDone {
                Button("Done", action: close)
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
    }

    // MARK: The host's settings

    @ViewBuilder private var hostSections: some View {
        if let state = client.settings.host, let shown = client.settings.displayed {
            calloutSection(state)
            streamSection(state, shown)
            Section {
                Toggle(isOn: binding(shown.prioritizeSpeed) { HostSettingsChange(prioritizeSpeed: $0) }) {
                    RowTitle(title: "Prioritize Encoding Speed", since: client.settings.pendingSince(.prioritizeSpeed))
                }
                .toggleStyle(.switch)
            } footer: {
                Footnote(text: "Lower latency when \(mac) is busy, at a softer picture.")
            }
            virtualDisplaySection(state, shown)
            sendAudioSection(state, shown)
            directWirelessSection(state, shown)
            awayFromHome
        } else if olderMac {
            Section {
                Label("Update Sill on \(mac) to change these from here.", systemImage: "arrow.down.circle")
                    .fixedSize(horizontal: false, vertical: true)
            }
        } else {
            Section {
                HStack(spacing: 8) {
                    ProgressView().controlSize(.small)
                    Text("Loading settings…")
                }
                .font(.footnote)
                .foregroundStyle(.secondary)
            }
        }
    }

    /// Something to know before touching anything: the hardware encoder is down, the host did not
    /// answer, or the link cannot carry the quality (with a button that picks what the host suggests).
    @ViewBuilder private func calloutSection(_ state: HostSettingsState) -> some View {
        let encoder = state.softwareEncoder
        let problem = client.settingsProblem
        let away = AwayCopy.callout(link: state.link, away: state.away, mac: mac)
        let rtt = away == nil && AwayCopy.showsRttCallout(away: state.away, remote: remoteRoute != nil, slowLink: client.slowLink)
        if encoder || problem != nil || away != nil || rtt {
            Section {
                if encoder {
                    Callout(text: "\(mac)’s hardware encoder is busy or not responding, so for now streams run at up to 60 fps at Standard.")
                }
                if let problem {
                    Callout(text: problem)
                }
                if let away {
                    Callout(text: away.text, button: away.button.map { b in
                        Callout.Action(title: b.title, spoken: b.spoken) { client.changeSettings(b.change) }
                    })
                } else if rtt {
                    Callout(text: "The picture is arriving slowly from \(mac). Choose Low quality or Standard resolution.")
                }
            }
        }
    }

    /// Quality, Resolution and Frame Rate, most changed first.
    private func streamSection(_ state: HostSettingsState, _ shown: StreamSettings) -> some View {
        Section {
            LabeledContent {
                Picker("Quality", selection: binding(shown.bitrate) { HostSettingsChange(bitrate: $0) }) {
                    ForEach(QualityPreset.allCases) { Text(Self.qualityTitle($0.rawValue)).tag($0.rawValue) }
                    if QualityPreset(rawValue: shown.bitrate) == nil {
                        // Set by hand on the host: shown, never offered (the host's menu does the same).
                        Text(Self.qualityTitle(shown.bitrate)).tag(shown.bitrate)
                    }
                }
                .pickerStyle(.menu)
                .labelsHidden()
                .fixedSize()
            } label: {
                RowTitle(title: "Quality", since: client.settings.pendingSince(.bitrate))
            }
            LabeledContent {
                Picker("Resolution", selection: binding(shown.captureScale) { HostSettingsChange(captureScale: $0) }) {
                    Text("Retina").tag(2.0)
                    Text("Standard").tag(1.0)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .fixedSize()
            } label: {
                RowTitle(title: "Resolution", since: client.settings.pendingSince(.captureScale))
            }
            LabeledContent {
                // A host-held value such as 90 selects no segment, as on the host.
                Picker("Frame Rate", selection: binding(shown.maxFPS) { HostSettingsChange(maxFPS: $0) }) {
                    Text("60 fps").tag(60)
                    Text("120 fps").tag(120)
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .fixedSize()
            } label: {
                RowTitle(title: "Frame Rate", since: client.settings.pendingSince(.maxFPS))
            }
        } footer: {
            VStack(alignment: .leading, spacing: 4) {
                Footnote(text: streamFooter)
                // Which quality these rows set, away from home or at home.
                if let note = AwayCopy.footnote(state.away, mac: mac, remoteAccessOn: client.macInfo?.remoteAccess == true) {
                    Footnote(text: note)
                }
            }
        }
    }

    private func virtualDisplaySection(_ state: HostSettingsState, _ shown: StreamSettings) -> some View {
        Section {
            // Off and impossible on this host: disabled, the reason under it. On, it can always be
            // turned off, as from the host's own menu.
            Toggle(isOn: binding(shown.virtualDisplay) { HostSettingsChange(virtualDisplay: $0) }) {
                RowTitle(title: "Virtual Display", since: client.settings.pendingSince(.virtualDisplay))
            }
            .toggleStyle(.switch)
            .disabled(!state.virtualDisplayAvailable && !shown.virtualDisplay)
            .help(state.virtualDisplayNote ?? "")
        } footer: {
            VStack(alignment: .leading, spacing: 4) {
                if let note = state.virtualDisplayNote {
                    Footnote(text: note, warning: true)
                } else {
                    Footnote(text: "The window you pick moves onto an invisible display on \(mac) while it streams, so it keeps updating when covered.")
                }
                Footnote(text: "These settings apply to every device streaming from \(mac). The stream restarts for a moment.")
            }
        }
    }

    /// Send Audio (beta), set from here for every device as Quality is, with Mute, this Mac's own,
    /// right under it while the host has sound. A host without sound (nil) shows the switch off and
    /// disabled, its footnote saying to update Sill there.
    private func sendAudioSection(_ state: HostSettingsState, _ shown: StreamSettings) -> some View {
        let send = shown.sendAudio
        return Section {
            Toggle(isOn: binding(send ?? false) { HostSettingsChange(sendAudio: $0) }) {
                HStack(spacing: 8) {
                    Text("Send Audio")
                    BetaTag()
                    PendingSpinner(since: client.settings.pendingSince(.sendAudio))
                }
            }
            .toggleStyle(.switch)
            .disabled(send == nil)
            .accessibilityLabel("Send Audio, beta")
            .help(send == nil ? "Update Sill on \(mac) to use this." : "")
            if client.macHasSound {
                Toggle(isOn: Binding(get: { client.soundMuted }, set: { client.setSoundMuted($0) })) {
                    Text("Mute")
                }
                .toggleStyle(.switch)
                .accessibilityLabel("Mute sound from \(mac)")
            }
        } footer: {
            VStack(alignment: .leading, spacing: 4) {
                if send == true, let note = state.audioNote {
                    Footnote(text: note, warning: true)
                }
                Footnote(text: Self.sendAudioFooter(send, muted: client.soundMuted, mac: mac, device: device))
            }
        }
    }

    /// Direct Wireless Connection: how devices reach the host, not how it streams. Disabled away from
    /// home and on a session the host says is not paired. No row for a host without it.
    @ViewBuilder private func directWirelessSection(_ state: HostSettingsState, _ shown: StreamSettings) -> some View {
        if let direct = shown.directWireless {
            let locked = Self.directWirelessLock(remote: remoteRoute != nil, takes: state.takesDirectWireless, mac: mac)
            Section {
                Toggle(isOn: binding(direct) { HostSettingsChange(directWireless: $0) }) {
                    RowTitle(title: "Direct Wireless Connection", since: client.settings.pendingSince(.directWireless))
                }
                .toggleStyle(.switch)
                .disabled(locked != nil)
                .help(locked == nil && client.connectedDirectly && direct ? "Turning this off disconnects this \(device)." : "")
            } footer: {
                VStack(alignment: .leading, spacing: 4) {
                    Footnote(text: locked ?? directFooter(on: direct))
                    if !state.persistent {
                        Footnote(text: "SillHost keeps these until it quits.")
                    }
                }
            }
        } else if !state.persistent {
            Section {} footer: { Footnote(text: "SillHost keeps these until it quits.") }
        }
    }

    /// Shows the value the panel displays; moving the control sends that one field. Nothing else
    /// ever sends (not `onChange(of:)`, not a state arriving).
    private func binding<V>(_ value: V, _ change: @escaping (V) -> HostSettingsChange) -> Binding<V> {
        Binding(get: { value }, set: { client.changeSettings(change($0)) })
    }

    // MARK: Away from home

    /// This connection's way in from afar, when it is one.
    private var remoteRoute: RemoteRoute? { client.remoteRoute }

    /// Whether this Mac is paired with the host and can reach it away from home, from the host's
    /// kind 18 (DiscoveryPolicy.awayFromHome). None from an older host.
    @ViewBuilder private var awayFromHome: some View {
        if let info = client.macInfo {
            switch DiscoveryPolicy.awayFromHome(saved: client.macInfoSaved, remoteSession: remoteRoute != nil,
                                                remoteAccess: info.remoteAccess, tlsAtHome: client.sessionAtHomeOverTLS) {
            case .paired(let reach):
                Section {
                    Label("Paired", systemImage: "checkmark.circle.fill")
                } header: {
                    Text("Away from Home")
                } footer: {
                    switch reach {
                    case .connected:
                        if let r = remoteRoute { Footnote(text: "Connected \(r.phrase).") }
                    case .reaches:
                        Footnote(text: "Away from home, Sill reaches \(mac) \(Self.reach(info)).")
                    case .turnOnRemoteAccess:
                        Footnote(text: Self.turnOnRemoteAccess(mac))
                    }
                }
            case .pairThisDevice(let atHome):
                Section {
                    Button("Pair This \(device)…", action: pairThisDevice)
                        .buttonStyle(.link)
                } header: {
                    Text("Away from Home")
                } footer: {
                    Footnote(text: atHome ? DiscoveryPolicy.HomeCopy.pairThisDeviceAtHome(mac: mac, device: device)
                                          : "Pair once to reach \(mac) through your VPN or the internet. \(mac) shows a code; scan it with this \(device).")
                }
            case .turnOnRemoteAccess:
                Section {} header: {
                    Text("Away from Home")
                } footer: {
                    Footnote(text: Self.turnOnRemoteAccess(mac))
                }
            }
        }
    }

    /// With Remote Access off on the host: how to reach it away from home.
    static func turnOnRemoteAccess(_ mac: String) -> String {
        "To reach \(mac) away from home, turn on Remote Access in Sill’s Settings on that Mac."
    }

    // MARK: This Mac

    /// This Mac's own preferences, after the host's: the clipboard while the host shares it, then
    /// Reverse Scrolling, then the hold before a thumbnail's window controls. Nothing here is sent but
    /// the clipboard's subscription.
    @ViewBuilder private var thisMacSections: some View {
        AppearanceSection()
        // The clipboard: only while the host says it shares it.
        if ClipboardPolicy.hostTakes(client.hostClipboard) {
            Section {
                Toggle(isOn: $clipboardOn) {
                    Text(ClipboardPolicy.Copy.switchTitle)
                }
                .toggleStyle(.switch)
                .onChange(of: clipboardOn) { _, _ in client.clipboardSwitchChanged() }
                if clipboardOn {
                    Toggle(isOn: $pasteRightAway) {
                        Text(ClipboardPolicy.Copy.rightAwayTitle(mac: mac))
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .toggleStyle(.switch)
                    LabeledContent {
                        Button("Paste") { sendThisMacsClipboard() }
                            .help(Self.pasteHint(mac: mac, rightAway: pasteRightAway))
                    } label: {
                        Text(ClipboardPolicy.Copy.rowTitle(mac: mac))
                    }
                }
            } header: {
                Text("This \(device)")
            } footer: {
                VStack(alignment: .leading, spacing: 4) {
                    if clipboardOn, let note = client.clipboardNote {
                        Footnote(text: note.text, warning: note.warning)
                            .accessibilityHidden(true)
                    }
                    Footnote(text: Self.clipboardFooter(on: clipboardOn, rightAway: pasteRightAway, mac: mac))
                }
            }
        }
        Section {
            Toggle(isOn: $reverseScroll) {
                Text("Reverse Scrolling")
            }
            .toggleStyle(.switch)
        } header: {
            // The group's title goes on its first section: the clipboard's, or this one.
            if !ClipboardPolicy.hostTakes(client.hostClipboard) { Text("This \(device)") }
        } footer: {
            Footnote(text: Self.reverseScrollFooter)
        }
    }

    /// The Settings group's Paste: this Mac's text goes to the host. A Mac's own app reads the
    /// pasteboard without a privacy prompt, so a plain button stands in for iOS's PasteButton.
    private func sendThisMacsClipboard() {
        guard let text = NSPasteboard.general.string(forType: .string), !text.isEmpty else {
            NSSound.beep()
            return
        }
        client.sendClipboard([text])
    }

    // MARK: Tour, Disconnect and version

    private var disconnectSection: some View {
        Section {
            Button {
                client.disconnect()
            } label: {
                Label("Disconnect from \(mac)", systemImage: "xmark.circle")
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
            .buttonStyle(.link)
            .accessibilityLabel("Disconnect from \(mac)")
        }
    }

    /// The last line: this app's version and build, "Sill 0.6.2 (1400)", selectable for a bug report
    /// and copyable from its context menu.
    @ViewBuilder private var versionSection: some View {
        if let label = VersionLabel(info: Bundle.main.infoDictionary) {
            Section {} footer: {
                Text(label.text)
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .textSelection(.enabled)
                    .contextMenu {
                        Button("Copy") {
                            NSPasteboard.general.clearContents()
                            NSPasteboard.general.setString(label.text, forType: .string)
                        }
                    }
                    .accessibilityLabel(label.spoken)
            }
        }
    }

    // MARK: Copy

    /// A quality as the menu lists it: "Balanced (15 Mbps)", or "Custom (12 Mbps)" for a bitrate
    /// set by hand on the host.
    static func qualityTitle(_ bitrate: Int) -> String {
        let name = QualityPreset(rawValue: bitrate)?.name ?? "Custom"
        return "\(name) (\(QualityPreset.mbps(bitrate)) Mbps)"
    }

    /// Under Send Audio's switch and the Mute row below it: on, that every device hears it and that
    /// Mute silences this one alone; off, what turning it on does; for a host without sound (nil),
    /// what to update. Each starts with "Beta.".
    static func sendAudioFooter(_ send: Bool?, muted: Bool, mac: String, device: String) -> String {
        let mute = " Mute silences it on this \(device) alone; \(mac) keeps sending and playing it."
            + (muted ? " This \(device) is muted." : "")
        switch send {
        case true?:
            return "Beta. Every connected device hears what streams, and \(mac) keeps playing it too." + mute
        case false?:
            return "Beta. Turn this on to hear what streams on every connected device; \(mac) keeps playing it too." + mute
        case nil:
            return "Beta. Update Sill on \(mac) to hear its sound on this \(device)."
        }
    }

    /// Under Reverse Scrolling: it turns this Mac's scrolling around on top of macOS's own Natural
    /// Scrolling setting, which it leaves alone.
    static let reverseScrollFooter = "Turns scrolling over the stream around. Your trackpad and mouse otherwise follow the Natural Scrolling setting in System Settings."

    /// Under the hold's row: what the length is for, in a mouse's words.
    static let thumbnailHoldFooter = "How long to press a window’s thumbnail before its close, minimize and full-screen controls appear, and before it can be dragged to another place."

    /// The Paste button's tooltip.
    static func pasteHint(mac: String, rightAway: Bool) -> String {
        rightAway ? "Pastes the text you copied on this Mac where \(mac)’s cursor is."
                  : "Sends the text you copied on this Mac to \(mac)’s clipboard."
    }

    /// The clipboard group's footnote, in a Mac's words (click, not tap).
    static func clipboardFooter(on: Bool, rightAway: Bool, mac: String) -> String {
        guard on else { return "Nothing you copy goes between this Mac and \(mac) while this is off." }
        if rightAway {
            return "Text you copy on \(mac) is ready to paste on this Mac. To paste on \(mac), copy text here and click Paste: it goes where \(mac)’s cursor is. With Paste on \(mac) Right Away off, Paste only puts it on \(mac)’s clipboard."
        }
        return "Text you copy on \(mac) is ready to paste on this Mac. To paste on \(mac), copy text here, click Paste, then press ⌘V there."
    }

    /// "through Tailscale (mac-mini.tail1234.ts.net)": the first VPN or internet address the host
    /// gave; otherwise "through your VPN or the internet".
    static func reach(_ info: MacInfo) -> String {
        guard let a = info.addresses.first(where: { $0.kind == MacAddress.vpn || $0.kind == MacAddress.internet }) else {
            return "through your VPN or the internet"
        }
        if a.kind == MacAddress.internet { return "over the internet (\(a.host))" }
        let name = a.via.isEmpty || a.via.hasPrefix("VPN (") ? "your VPN" : a.via
        return "through \(name) (\(a.host))"
    }

    /// Under the host's name: what actually runs, then how this Mac's connection reaches the host
    /// ("… · 15 Mbps · Wi-Fi"). A no-break space before each "·" keeps it with the value before it.
    static func readout(_ stream: RunningStream?, route: DiscoveryPolicy.Method? = nil) -> String {
        let values = stream.map { ["\($0.width)×\($0.height)", "\($0.fps)\u{00A0}fps", "\($0.mbps)\u{00A0}Mbps"] } ?? ["Not streaming"]
        return (values + [route?.word].compactMap { $0 }).joined(separator: "\u{00A0}· ")
    }

    /// "48 ms", the last second's median round trip; "–" for a second without a pong.
    static func rttText(_ stats: StreamClient.LinkStats?) -> String {
        stats?.rtt.map { "\($0.median)\u{00A0}ms" } ?? "–"
    }

    /// The readout as VoiceOver says it, ending in how this Mac reaches the host.
    static func spokenReadout(_ stream: RunningStream?, route: DiscoveryPolicy.Method? = nil, remote: RemoteRoute? = nil,
                              rttMs: Int? = nil) -> String {
        var link = route.map { ", " + spoken($0) } ?? ""
        if let remote {
            link = ", connected \(remote.phrase)" + (rttMs.map { ", \($0) millisecond round trip" } ?? "")
        }
        guard let s = stream else { return "Not streaming" + link }
        return "Streaming \(s.width) by \(s.height), \(s.fps) frames per second, \(s.mbps) megabits per second"
            + (s.onVirtualDisplay ? ", on the virtual display" : "") + link
    }

    private static func spoken(_ route: DiscoveryPolicy.Method) -> String {
        switch route {
        case .wired: return "connected by cable"
        case .wifi: return "connected over Wi-Fi"
        case .direct: return "connected directly"
        }
    }

    /// Why the Direct Wireless Connection switch is disabled, or nil while this Mac may change it.
    static func directWirelessLock(remote: Bool, takes: Bool, mac: String) -> String? {
        if remote { return "Change this on \(mac), or from a device near it." }
        if !takes { return "Change this on \(mac), or from a device paired with it." }
        return nil
    }

    /// Under the Direct Wireless Connection row: what it does and costs, and, while it is on and this
    /// Mac is connected over it, what turning it off does to this Mac.
    private func directFooter(on: Bool) -> String {
        var text = "Lets devices reach \(mac) without a shared Wi\u{2011}Fi network, the way AirDrop does. While it’s on, streaming over Wi\u{2011}Fi can stutter."
        if on, client.connectedDirectly { text += " This \(device) is connected directly: turning this off disconnects it." }
        return text
    }

    /// Under the stream rows: what Quality counts and what its top presets need. A frame rate limit
    /// above what this screen shows changes nothing for it; away from home this Mac asks for 60 fps.
    private var streamFooter: String {
        _ = powerState
        var text = "Quality is per 60 fps; a 120 fps stream gets twice as much. " + QualityPreset.fastLinkNote
        let away = client.awayCapsFrameRate
        let wanted = StreamClient.wantedFPS(remote: away)
        guard wanted < 120 else { return text }
        if away, StreamClient.wantedFPS() > wanted {
            text += " Away from home, this \(device) asks for \(wanted) fps, which halves the data \(mac) sends."
        } else if ProcessInfo.processInfo.isLowPowerModeEnabled, StreamClient.screenMaximumFPS() >= 120 {
            text += " Low Power Mode holds this \(device) to \(wanted) fps."
        } else {
            text += " This \(device)’s display shows up to \(wanted) fps."
        }
        return text
    }
}

// MARK: - Rows

/// "Beta" after a row's title: small, muted, in a thin capsule. Hidden from VoiceOver: the row's
/// label says "beta".
private struct BetaTag: View {
    var body: some View {
        Text("Beta")
            .font(.caption2.weight(.semibold))
            .foregroundStyle(.secondary)
            .padding(.horizontal, 6)
            .padding(.vertical, 1)
            .overlay(Capsule().strokeBorder(Color.secondary.opacity(0.6), lineWidth: 1))
            .fixedSize()
            .accessibilityHidden(true)
    }
}

/// A row's title with the pending spinner beside it.
private struct RowTitle: View {
    let title: String
    let since: Double?
    var body: some View {
        HStack(spacing: 6) {
            Text(title)
            PendingSpinner(since: since)
        }
    }
}

/// Click and Hold for Window Controls (ThumbnailHold): the title, the length beside it ("0.5 s") and
/// a stepper, a tenth of a second a click from 0.2 to 2 s, counting whole tenths. One adjustable
/// element for VoiceOver.
private struct ThumbnailHoldRow: View {
    let seconds: Double
    let set: (Double) -> Void
    var body: some View {
        LabeledContent {
            HStack(spacing: 6) {
                Text(ThumbnailHold.valueText(seconds))
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                    .fixedSize()
                Stepper("", value: Binding(get: { ThumbnailHold.tenths(seconds) },
                                           set: { set(ThumbnailHold.seconds(tenths: $0)) }),
                        in: ThumbnailHold.tenthsRange)
                    .labelsHidden()
            }
        } label: {
            Text(Self.title).fixedSize(horizontal: false, vertical: true)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Self.spokenTitle)
        .accessibilityValue(ThumbnailHold.spokenValue(seconds))
        .accessibilityAdjustableAction { direction in
            switch direction {
            case .increment: set(ThumbnailHold.adjusted(seconds, up: true))
            case .decrement: set(ThumbnailHold.adjusted(seconds, up: false))
            @unknown default: break
            }
        }
    }

    /// iOS says "Hold to Show Window Controls" for a finger; a mouse clicks and holds.
    static let title = "Click and Hold for Window Controls"
    static let spokenTitle = "Click and hold for window controls"
}

/// A small spinner shown only once a pick has waited 300 ms for its answer: a quick host never makes
/// it flicker.
private struct PendingSpinner: View {
    let since: Double?
    @State private var shown = false
    var body: some View {
        ZStack {
            if shown { ProgressView().controlSize(.small) }
        }
        .frame(width: shown ? nil : 0)
        .accessibilityHidden(true)
        .task(id: since) {
            shown = false
            guard let since else { return }
            let wait = 0.3 - (ProcessInfo.processInfo.systemUptime - since)
            if wait > 0 { try? await Task.sleep(for: .seconds(wait)) }
            if !Task.isCancelled { shown = true }
        }
    }
}

/// A section's footer text: small and muted; orange with a warning sign for a problem.
private struct Footnote: View {
    let text: String
    var warning = false
    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            if warning { Image(systemName: "exclamationmark.triangle.fill").accessibilityHidden(true) }
            Text(text)
        }
        .font(.footnote)
        .foregroundStyle(warning ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.secondary))
        .fixedSize(horizontal: false, vertical: true)
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// Something to know before touching anything, with an optional button that picks what the host
/// recommends. Above the groups.
private struct Callout: View {
    struct Action {
        let title: String
        let spoken: String
        let perform: () -> Void
    }
    let text: String
    var button: Action? = nil
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange).accessibilityHidden(true)
                Text(text).fixedSize(horizontal: false, vertical: true)
            }
            .accessibilityElement(children: .combine)
            if let button {
                Button(button.title, action: button.perform)
                    .controlSize(.small)
                    .accessibilityLabel(button.spoken)
            }
        }
        .font(.callout)
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 2)
    }
}
