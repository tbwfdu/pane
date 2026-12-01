// Ported from Sill's iOS client (iOSClient/PairingOverlay.swift), Apache-2.0. macOS changes: no
// camera, so the overlay always takes the typed path (the iOS "Enter Code Instead" mode) and has no
// scanner toggle; no Duo fold or ConnectLayout (a centred panel); no UIKit EscapeKey (Esc reaches the
// Cancel button's `.cancelAction` shortcut and `.onExitCommand`); Mac controls and sizes.

import SwiftUI
import StreamProtocol

/// Pair This Mac…: over the stream while this device is connected at home, in the view hierarchy.
/// Opening it asks the Mac to show its code (kind 21); the code is typed (the address comes from
/// this connection's kind 18). A pairing here never moves the session: the pairing connection closes
/// and the home session goes on. Also where an outside sill://pair link is confirmed while
/// connected, and its pairing then runs to its end.
struct PairingOverlay: View {
    @ObservedObject var client: StreamClient
    let close: () -> Void
    @State private var code = ""
    @State private var asked = false
    /// An outside link confirmed here: the name of its Mac, whose pairing this overlay now shows.
    @State private var linkName: String?
    @FocusState private var codeFocused: Bool
    @AccessibilityFocusState private var titleFocused: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    init(client: StreamClient, close: @escaping () -> Void) {
        self.client = client
        self.close = close
    }

    private var mac: String { client.macName.isEmpty ? "your Mac" : client.macName }
    private var working: Bool { if case .working = client.pairing { return true }; return false }

    var body: some View {
        ZStack {
            // What is under the overlay is the stream: the backdrop takes the clicks so none reach it.
            Color.black.opacity(0.55)
                .contentShape(Rectangle())
                .onTapGesture {}
                .accessibilityHidden(true)
            Group {
                if let link = client.pendingLink {
                    LinkConfirmation(link: link, pair: {
                        // The overlay stays, now for this link's pairing.
                        linkName = link.name
                        client.confirmPendingLink()
                    }, cancel: cancel)
                } else if let linkName {
                    linkProgress(linkName)
                } else {
                    content
                }
            }
            .frame(width: 420, alignment: .leading)
            .padding(24)
            .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(Palette.card))
            .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.1), lineWidth: 1))
            .shadow(color: .black.opacity(0.5), radius: 24, y: 8)
            .padding(24)
        }
        .transition(.opacity)
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(.isModal)
        .accessibilityAction(.escape, cancel)
        .onExitCommand(perform: cancel)
        .onAppear {
            titleFocused = true
            // "Show your pairing code": the Mac opens its pairing window by itself (a plain door), or
            // its ask rule says whether it does (a door that speaks TLS: the line under the title).
            if !asked, client.pendingLink == nil, client.connected { asked = true; client.requestPairingCode(mac: mac) }
        }
        // The Mac's answer to that ask, spoken: a line that says no code is showing, or why, must be heard.
        .onChange(of: client.overlayAskLine) { _, line in
            if let line, line != DiscoveryPolicy.HomeCopy.overlayAsking(mac: mac) { AccessibilityNotification.Announcement(line).post() }
        }
        .task(id: client.pairing) {
            // Paired: says so, then fades after a second; the stream never stopped.
            guard case .paired = client.pairing else { return }
            try? await Task.sleep(for: .seconds(1))
            if !Task.isCancelled {
                withAnimation(reduceMotion ? nil : .easeOut(duration: 0.25)) { close() }
                client.pairing = .idle
                client.endOverlayAsk(withdraw: false)      // its window closed as used
            }
        }
    }

    /// Cancel and Esc: a pairing still dialing stops, an outside link waiting here is dropped rather
    /// than shown again later, and a code the Mac showed for this overlay's ask is withdrawn rather
    /// than left up for its 5 minutes.
    private func cancel() {
        client.cancelPendingLink()
        client.cancelPairing()
        client.endOverlayAsk(withdraw: true)
        close()
    }

    private var content: some View {
        VStack(alignment: .leading, spacing: 14) {
            title
            codeField
            status
            HStack(spacing: 12) {
                pairButton
                cancelButton
            }
        }
        .onAppear {
            DispatchQueue.main.async { codeFocused = true }
        }
    }

    /// An outside link's pairing, once confirmed: its progress, its error or "Paired with…" (which
    /// fades the overlay after a second), and Cancel. No code field: the link may name another Mac
    /// than the one this session streams.
    private func linkProgress(_ name: String) -> some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Pair with \(name)")
                .font(.system(size: 17, weight: .semibold))
                .foregroundStyle(ConnectPalette.text)
                .fixedSize(horizontal: false, vertical: true)
                .accessibilityAddTraits(.isHeader)
                .accessibilityFocused($titleFocused)
            status
            cancelButton
        }
        .onAppear { titleFocused = true }
    }

    private var title: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text("Enter the Code from \(mac)")
                .font(.system(size: 17, weight: .semibold))
                .foregroundStyle(ConnectPalette.text)
                .fixedSize(horizontal: false, vertical: true)
                .accessibilityAddTraits(.isHeader)
                .accessibilityFocused($titleFocused)
            // Over a door that speaks TLS, what the Mac answered this overlay's ask; over a plain
            // one, which always opens a window for kind 21, that a code is showing.
            Text(client.overlayAskLine ?? DiscoveryPolicy.HomeCopy.overlayShowing(mac: mac))
                .font(.system(size: 13))
                .foregroundStyle(ConnectPalette.muted)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var codeField: some View {
        PairingField(prompt: "0000 0000 0000", label: "Code", text: $code, monospaced: true)
            .focused($codeFocused)
            .onSubmit(pairTyped)
            .onChange(of: code) { _, typed in
                let grouped = PairingField.grouped(typed)
                if grouped != typed { code = grouped }
            }
            .disabled(working)
    }

    private var pairButton: some View {
        Button(action: pairTyped) {
            Text("Pair").frame(minWidth: 64)
        }
        .buttonStyle(.borderedProminent)
        .controlSize(.large)
        .disabled(working)
    }

    /// The typed path here needs only the code: over a session at home that speaks TLS it goes to
    /// the session's own row, pinned to the key the session saw; over any other, to the address from
    /// this connection's kind 18 (StreamClient.pairOverlayTyped).
    private func pairTyped() {
        guard !working else { return }
        codeFocused = false
        client.pairOverlayTyped(code: code, mac: mac)
    }

    @ViewBuilder private var status: some View {
        switch client.pairing {
        case .working(let text):
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text(text)
            }
            .font(.system(size: 13))
            .foregroundStyle(ConnectPalette.muted)
            .accessibilityElement(children: .combine)
        case .paired(let name):
            Label("Paired with \(name).", systemImage: "checkmark.circle.fill")
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(ConnectPalette.text)
                .onAppear { AccessibilityNotification.Announcement("Paired with \(name).").post() }
        case .failed(let p):
            ProblemLine(text: p.text)
        case .idle:
            EmptyView()
        }
    }

    private var cancelButton: some View {
        Button("Cancel", action: cancel)
            .controlSize(.large)
            .keyboardShortcut(.cancelAction)
    }
}
