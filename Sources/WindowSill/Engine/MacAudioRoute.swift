import CoreAudio
import Foundation

/// The Mac's default output device, as AudioOutput needs it in place of iOS's AVAudioSession: its name,
/// its output latency and IO buffer (for the playout's need), and a notification when it changes.
enum MacAudioRoute {
    /// Posted (on no particular thread) when the default output device, or its latency, changes.
    static let changed = Notification.Name("WindowSill.audioRouteChanged")

    private static let lock = NSLock()
    private static var watching = false

    /// Starts watching the default output device, once for the app.
    static func startWatching() {
        lock.lock(); defer { lock.unlock() }
        guard !watching else { return }
        watching = true
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &address, nil) { _, _ in
            NotificationCenter.default.post(name: changed, object: nil)
        }
    }

    private static var defaultOutput: AudioDeviceID? {
        var id = AudioDeviceID(0)
        var size = UInt32(MemoryLayout<AudioDeviceID>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        let status = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &id)
        return status == noErr && id != 0 ? id : nil
    }

    private static func uint32(_ selector: AudioObjectPropertySelector, of device: AudioDeviceID,
                               scope: AudioObjectPropertyScope = kAudioDevicePropertyScopeOutput) -> UInt32? {
        var value = UInt32(0)
        var size = UInt32(MemoryLayout<UInt32>.size)
        var address = AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
        return AudioObjectGetPropertyData(device, &address, 0, nil, &size, &value) == noErr ? value : nil
    }

    private static func sampleRate(of device: AudioDeviceID) -> Double {
        var value = Float64(0)
        var size = UInt32(MemoryLayout<Float64>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyNominalSampleRate,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        let ok = AudioObjectGetPropertyData(device, &address, 0, nil, &size, &value) == noErr
        return ok && value > 0 ? value : 48_000
    }

    /// The device's name, as the console's route line shows it.
    static var outputName: String? {
        guard let device = defaultOutput else { return nil }
        var name: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioObjectPropertyName,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        guard AudioObjectGetPropertyData(device, &address, 0, nil, &size, &name) == noErr, let name else { return nil }
        return name.takeRetainedValue() as String
    }

    /// The device's own latency, its safety offset and its first output stream's latency, in seconds.
    static var outputLatency: Double {
        guard let device = defaultOutput else { return 0 }
        let rate = sampleRate(of: device)
        var frames = UInt32(0)
        frames += uint32(kAudioDevicePropertyLatency, of: device) ?? 0
        frames += uint32(kAudioDevicePropertySafetyOffset, of: device) ?? 0
        // The first output stream's latency.
        var size = UInt32(0)
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyStreams,
                                                 mScope: kAudioDevicePropertyScopeOutput,
                                                 mElement: kAudioObjectPropertyElementMain)
        if AudioObjectGetPropertyDataSize(device, &address, 0, nil, &size) == noErr, size >= UInt32(MemoryLayout<AudioStreamID>.size) {
            var streams = [AudioStreamID](repeating: 0, count: Int(size) / MemoryLayout<AudioStreamID>.size)
            if AudioObjectGetPropertyData(device, &address, 0, nil, &size, &streams) == noErr, let first = streams.first {
                frames += uint32(kAudioStreamPropertyLatency, of: first, scope: kAudioObjectPropertyScopeGlobal) ?? 0
            }
        }
        return Double(frames) / rate
    }

    /// The device's IO buffer, in seconds.
    static var ioBufferDuration: Double {
        guard let device = defaultOutput else { return 0.005 }
        let frames = uint32(kAudioDevicePropertyBufferFrameSize, of: device, scope: kAudioObjectPropertyScopeGlobal) ?? 256
        return Double(frames) / sampleRate(of: device)
    }
}
