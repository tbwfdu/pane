import XCTest
import Carbon.HIToolbox
import AppKit
@testable import WindowSill
import StreamProtocol

/// The Mac-only pieces the port added: this Mac's keys as the wire's HID usages, its modifier flags,
/// and the letterboxed picture's geometry that every pointer position goes through.
final class InputMappingTests: XCTestCase {
    func testLettersDigitsAndEditingKeysMapToHIDUsages() {
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_ANSI_A)), 0x04)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_ANSI_Z)), 0x1D)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_ANSI_1)), 0x1E)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_ANSI_0)), 0x27)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_Return)), 0x28)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_Escape)), 0x29)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_Delete)), 0x2A)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_ForwardDelete)), 0x4C)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_LeftArrow)), 0x50)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_F12)), 0x45)
    }

    func testModifierKeysMapToTheirSidedUsages() {
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_Command)), 0xE3)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_RightCommand)), 0xE7)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_Shift)), 0xE1)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_RightOption)), 0xE6)
        XCTAssertEqual(HIDUsage.of(keyCode: UInt16(kVK_Control)), 0xE0)
    }

    func testKeysTheHostHasNoKeyForAreNotMapped() {
        XCTAssertNil(HIDUsage.of(keyCode: UInt16(kVK_ANSI_Keypad5)))
        XCTAssertNil(HIDUsage.of(keyCode: UInt16(kVK_Function)))
    }

    func testEveryMappedKeyIsOneTheWireForwards() {
        for code in 0...127 {
            guard let usage = HIDUsage.of(keyCode: UInt16(code)) else { continue }
            let known = ForwardedKeys.keyUsages.contains(usage) || ForwardedKeys.characterUsages.contains(usage)
                || KeyModifiers.flag(forKey: usage) != nil || (0x3A...0x45).contains(usage)
            XCTAssertTrue(known, "keyCode \(code) maps to 0x\(String(usage, radix: 16)), which nothing forwards")
        }
    }

    func testWireModifiersKeepOnlyTheFourModifiersAndCapsLock() {
        let flags: NSEvent.ModifierFlags = [.command, .shift, .function, .numericPad]
        XCTAssertEqual(StreamInputView.wireModifiers(flags), KeyModifiers.command.rawValue | KeyModifiers.shift.rawValue)
        XCTAssertEqual(StreamInputView.wireModifiers([.capsLock]), KeyModifiers.capsLock.rawValue)
    }

    func testVideoRectLetterboxesAsTheLayerDraws() {
        let rect = HEVCDisplayView.videoRect(in: CGRect(x: 0, y: 0, width: 1000, height: 1000),
                                             videoSize: CGSize(width: 1920, height: 1080))
        XCTAssertEqual(rect.width, 1000, accuracy: 0.001)
        XCTAssertEqual(rect.height, 562.5, accuracy: 0.001)
        XCTAssertEqual(rect.minY, 218.75, accuracy: 0.001)
        XCTAssertEqual(HEVCDisplayView.videoRect(in: CGRect(x: 0, y: 0, width: 10, height: 10), videoSize: .zero), .zero)
    }

    func testDeviceWordIsMacOnAMac() {
        XCTAssertEqual(StreamClient.deviceWord, "Mac")
    }
}
