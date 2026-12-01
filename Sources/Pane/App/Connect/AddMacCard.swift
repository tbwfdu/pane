// Ported from Sill's iOS client (iOSClient/AddMacCard.swift: AddMacCard, PairingField, ProblemLine,
// LinkConfirmation), Apache-2.0. macOS changes: no camera, so the card always takes the typed path
// (the iOS "Enter Code Instead" mode) and has no scanner toggle; no ConnectLayout (Duo fold, short
// side-by-side card); no UIKit keyboard types or EscapeKey (Esc reaches the Cancel button's
// `.cancelAction` shortcut and `.onExitCommand`); Mac controls and sizes.

import SwiftUI
import StreamProtocol

/// Add a Mac, unfolded in the connect screen's column in place of the rows: the address and the
/// 12-digit code that Sill shows on the Mac. Pairing progress and every error show inline, never in
/// an alert. A sill://pair link typed or pasted into the address field pairs as the link says.
///
/// The home card is the same card for a row whose Mac shows its code because a click asked (`home`,
/// the row's name): the code alone, going to the door the ask reached (StreamClient.pairHome).
struct AddMacCard: View {
    @ObservedObject var client: StreamClient
    /// Folds the card back (Cancel, Esc).
    let close: () -> Void
    /// The home card's Mac, as its row names it; nil for Add a Mac.
    var home: String? = nil

    @State private var address = ""
    @State private var code = ""
    @FocusState private var focus: Field?
    enum Field: Hashable { case address, code }

    private var working: Bool {
        if case .working = client.pairing { return true }
        if case .paired = client.pairing { return true }
        return false
    }
    private var problem: PairingProblem? { if case .failed(let p) = client.pairing { return p }; return nil }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            words
            fields
            progress
            HStack(spacing: 12) {
                pairButton
                Button("Cancel", action: close)
                    .controlSize(.large)
                    .keyboardShortcut(.cancelAction)
            }
            .padding(.top, 2)
        }
        .onExitCommand(perform: close)
        .accessibilityAction(.escape, close)
        .onAppear {
            // A beat later, once the card is in the window, so the field takes the keyboard.
            DispatchQueue.main.async { focus = home == nil ? .address : .code }
        }
    }

    // MARK: Words

    @ViewBuilder private var words: some View {
        if let mac = home {
            // The Mac shows its code now, and the code alone goes to the door the ask reached.
            Text(DiscoveryPolicy.HomeCopy.typeCode(mac: mac))
                .font(.system(size: 13))
                .foregroundStyle(ConnectPalette.text)
                .fixedSize(horizontal: false, vertical: true)
        } else {
            Text("Pair once, and Sill reaches your Mac from anywhere, through your VPN or the internet.")
                .font(.system(size: 13))
                .foregroundStyle(ConnectPalette.muted)
                .fixedSize(horizontal: false, vertical: true)
            Text("On your Mac, choose Pair iPhone or iPad\u{2026} in the Sill menu, then type the address and code that Sill shows.")
                .font(.system(size: 13))
                .foregroundStyle(ConnectPalette.text)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    // MARK: The typed path

    private var fields: some View {
        VStack(alignment: .leading, spacing: 8) {
            // The home card dials the door its ask reached: the code alone.
            if home == nil {
                PairingField(prompt: "100.101.102.103 or mac.example.net", label: "Address", text: $address)
                    .focused($focus, equals: .address)
                    .onSubmit { focus = .code }
                if let problem, problem.field == .address { ProblemLine(text: problem.text) }
            }
            PairingField(prompt: "0000 0000 0000", label: "Code", text: $code, monospaced: true)
                .focused($focus, equals: .code)
                .onSubmit(pair)
                .onChange(of: code) { _, typed in
                    let grouped = PairingField.grouped(typed)
                    if grouped != typed { code = grouped }
                }
            if let problem, problem.field == .code { ProblemLine(text: problem.text) }
        }
        .disabled(working)
    }

    private var pairButton: some View {
        Button(action: pair) {
            Text("Pair").frame(minWidth: 64)
        }
        .glassButtonStyle(prominent: true)
        .controlSize(.large)
        .disabled(working)
        .help(home == nil ? "Pairs with the Mac at this address." : "Pairs with \(home ?? "the Mac") using this code.")
    }

    private func pair() {
        guard !working else { return }
        focus = nil
        if home != nil {
            client.pairHome(code: code)
        } else {
            client.pairTyped(code: code, address: address, overlay: false)
        }
    }

    // MARK: Progress and errors

    @ViewBuilder private var progress: some View {
        switch client.pairing {
        case .working(let text):
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text(text)
            }
            .font(.system(size: 13))
            .foregroundStyle(ConnectPalette.muted)
            .frame(minHeight: 20)
            .accessibilityElement(children: .combine)
        case .paired(let name):
            Label("Paired with \(name).", systemImage: "checkmark.circle.fill")
                .font(.system(size: 13))
                .foregroundStyle(ConnectPalette.text)
        case .failed(let p) where p.field == .card:
            ProblemLine(text: p.text)
        default:
            EmptyView()
        }
    }
}

/// A text field on the drawer's control colour, for an address or a pairing code.
struct PairingField: View {
    let prompt: String
    let label: String
    @Binding var text: String
    var monospaced = false

    var body: some View {
        TextField(label, text: $text, prompt: Text(prompt).foregroundColor(ConnectPalette.muted))
            .labelsHidden()
            .font(monospaced ? .system(size: 14, design: .monospaced) : .system(size: 14).monospacedDigit())
            .foregroundStyle(ConnectPalette.text)
            .textFieldStyle(.plain)
            .autocorrectionDisabled()
            .accessibilityLabel(label)
            .frame(height: 34)
            .padding(.horizontal, 12)
            .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(ConnectPalette.control))
            .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.08), lineWidth: 1))
    }

    /// "4829 1355 7208" as it is typed or pasted: digits only, at most 12, in groups of 4.
    static func grouped(_ text: String) -> String {
        let digits = text.filter { $0.isASCII && $0.isNumber }.prefix(12)
        return stride(from: 0, to: digits.count, by: 4).map { i -> String in
            let start = digits.index(digits.startIndex, offsetBy: i)
            return String(digits[start..<digits.index(start, offsetBy: min(4, digits.count - i))])
        }.joined(separator: " ")
    }
}

/// An inline problem, orange, under the field it belongs to; VoiceOver announces it.
struct ProblemLine: View {
    let text: String
    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Image(systemName: "exclamationmark.triangle.fill").accessibilityHidden(true)
            Text(text).fixedSize(horizontal: false, vertical: true)
        }
        .font(.system(size: 13))
        .foregroundStyle(Color.orange)
        .textSelection(.enabled)
        .accessibilityElement(children: .combine)
        .onAppear { AccessibilityNotification.Announcement(text).post() }
        .onChange(of: text) { _, t in AccessibilityNotification.Announcement(t).post() }
    }
}

/// A sill://pair link from outside the app, waiting for the person: shown in the card's place on
/// the connect screen, or over the stream. Never acted on by itself: a poster or a message could
/// otherwise add a look-alike "Mac" that collects keystrokes.
struct LinkConfirmation: View {
    let link: PairLink
    let pair: () -> Void
    let cancel: () -> Void

    private var at: String { link.addresses.first?.text ?? "its address" }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Pair with \(link.name) at \(at)?")
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(ConnectPalette.text)
                .fixedSize(horizontal: false, vertical: true)
                .accessibilityAddTraits(.isHeader)
            Text("Only pair with a code your own Mac shows.")
                .font(.system(size: 13))
                .foregroundStyle(ConnectPalette.muted)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 12) {
                Button(action: pair) {
                    Text("Pair").frame(minWidth: 64)
                }
                .glassButtonStyle(prominent: true)
                .controlSize(.large)
                Button("Cancel", action: cancel)
                    .controlSize(.large)
                    .keyboardShortcut(.cancelAction)
            }
            .padding(.top, 2)
        }
        .onExitCommand(perform: cancel)
        .accessibilityAction(.escape, cancel)
    }
}
