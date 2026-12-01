import Combine
import Foundation
import StreamProtocol

// MARK: - Client stats reporter

/// Sends what this device sees (fps, frame age, RTT) to the host once a second while connected,
/// so the Mac's log carries the device-side numbers. Created once by the app, next to the
/// app's `StreamClient`; runs in Release too, since it costs one tiny message a second.
///
/// Each report is one second the client closed (`StreamClient.linkStats`), sent as it closes. It
/// has no timer of its own: a second timer drifting against the client's would now and then send
/// a second twice or skip one. The client closes seconds only while connected, so nothing is sent
/// between sessions and nothing ticks in the background.
///
/// Holds the client weakly: the client is owned by `ContentView`'s `@StateObject`, and the sink
/// only captures `self` weakly, so nothing here keeps anything alive. Main thread.
final class ClientStatsReporter: ObservableObject {
    private weak var client: StreamClient?
    private var subscription: AnyCancellable?

    /// Idempotent: `onAppear` can fire more than once.
    func attach(to client: StreamClient) {
        guard self.client !== client else { return }
        self.client = client
        subscription = client.$linkStats
            .compactMap { $0 }   // nil is "not measured yet" or a teardown, never a report
            .sink { [weak self] stats in self?.report(stats) }
    }

    /// The wire keeps its first four fields for older hosts: medians there, -1 for a second without
    /// a sample; the maxima ride in the optional fields that only newer hosts read.
    private func report(_ s: StreamClient.LinkStats) {
        guard let client, client.connected else { return }
        let stats = ClientStats(fps: s.fps,
                                frameAgeMs: s.frameAge?.median ?? -1,
                                rttMs: s.rtt?.median ?? -1,
                                device: Self.deviceName,
                                frameAgeMaxMs: s.frameAge?.max ?? -1,
                                rttMaxMs: s.rtt?.max ?? -1,
                                audioBehindMs: s.soundBehindMs,
                                audioLate: s.soundLate)
        client.send(.clientStats, payload: Wire.encode(stats))
    }

    /// "iPad (iPad14,1)": the user-visible name is generic on iOS 16+ without an entitlement, so the
    /// hardware identifier is what tells an iPad Mini from a simulator in the Mac's log.
    static let deviceName: String = {
        let name = UIDevice.current.name
        let id = hardwareIdentifier
        return id.isEmpty ? name : "\(name) (\(id))"
    }()

    /// "Mac15,3": the Mac's model identifier (sysctl hw.model), also what a pairing request gives as the
    /// model. Ported from Sill's iOS client, which reads uname's machine field there.
    static var hardwareIdentifier: String {
        var size = 0
        guard sysctlbyname("hw.model", nil, &size, nil, 0) == 0, size > 0 else { return "" }
        var bytes = [CChar](repeating: 0, count: size)
        guard sysctlbyname("hw.model", &bytes, &size, nil, 0) == 0 else { return "" }
        return String(cString: bytes)
    }
}
