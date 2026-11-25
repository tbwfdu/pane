import AppKit
import Carbon.HIToolbox
import SwiftUI
import StreamProtocol

// The picture's input on a Mac: this Mac's own mouse, trackpad and keyboard, sent to the streamed Mac.
//
// The iOS client turns touches, the Pencil and an iPad's pointer into the same InputEvents
// (InputOverlay.swift upstream). A Mac has a real pointer and a real keyboard, so this view is far
// simpler: every position is a fraction of the video frame (letterboxed as the display layer draws it,
// and through the picture's zoom), every scroll keeps the trackpad's own phases and momentum, and every
// key goes by its USB HID usage, as an iPad's hardware keyboard sends it.

/// The view over the picture that takes this Mac's input. Main thread.
final class StreamInputView: NSView, NSTextInputClient {
    weak var client: StreamClient?
    /// The picture's zoom (pinch on the trackpad, View › Zoom). Read for every position, written by a pinch.
    var zoomModel: StreamZoomModel?
    /// ⌘ shortcuts go to the Mac while the picture has the keyboard (View › Send ⌘ Shortcuts to Mac).
    /// Shortcuts that also hold ⌃⌥ stay Window Sill's own, so its menus can always be reached.
    static let sendShortcutsKey = "WindowSill.sendShortcuts"
    static var sendShortcuts: Bool {
        UserDefaults.standard.object(forKey: sendShortcutsKey) == nil ? true : UserDefaults.standard.bool(forKey: sendShortcutsKey)
    }

    private var tracking: NSTrackingArea?
    /// Keys whose down went to the Mac and whose up has not (HID usages), so each up goes, and every one
    /// still down comes up when the picture loses the keyboard.
    private var keysDown: Set<UInt16> = []
    /// The modifier keys down on this Mac, as HID usages (flagsChanged).
    private var modifierKeysDown: Set<UInt16> = []
    /// Between a scroll gesture's began and its ended, and between momentum's began and ended.
    private var gestureOpen = false
    private var momentumOpen = false
    /// Where a scroll gesture began, so the whole gesture lands where the pointer was.
    private var scrollAnchor: CGPoint?
    /// Text an input method is composing (marked text), shown by the system's candidate window; nothing
    /// reaches the Mac until it is chosen.
    private var marked = NSMutableAttributedString()
    private var lastCursorShape: StreamClient.CursorShape?
    private var cursor: NSCursor?

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    // MARK: Geometry

    private var videoRect: CGRect {
        HEVCDisplayView.videoRect(in: bounds, videoSize: client?.videoSize ?? .zero)
    }

    private var zoom: StreamZoom { zoomModel?.zoom ?? StreamZoom() }

    /// A point in this view as a fraction of the video frame; nil outside it unless `clamped`.
    private func normalized(_ point: CGPoint, clamped: Bool) -> CGPoint? {
        let rect = videoRect
        guard rect.width > 0, rect.height > 0 else { return nil }
        let u = zoom.unzoomedPoint(point, in: bounds.size)
        let x = (u.x - rect.minX) / rect.width
        let y = (u.y - rect.minY) / rect.height
        if x < 0 || x > 1 || y < 0 || y > 1 {
            guard clamped else { return nil }
            return CGPoint(x: min(max(x, 0), 1), y: min(max(y, 0), 1))
        }
        return CGPoint(x: x, y: y)
    }

    private func location(_ event: NSEvent) -> CGPoint { convert(event.locationInWindow, from: nil) }

    private func send(_ event: InputEvent) {
        client?.sendInput(event)
    }

    private func sendPointer(_ action: PointerAction, _ event: NSEvent, clamped: Bool) {
        guard let p = normalized(location(event), clamped: clamped) else { return }
        // This Mac draws its own pointer (AppKit's cursor): the sprite stays hidden while this device has it.
        client?.setOwnPointer(nil, from: .none)
        send(.pointer(action, x: Double(p.x), y: Double(p.y)))
    }

    // MARK: Tracking and the cursor

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let tracking { removeTrackingArea(tracking) }
        let area = NSTrackingArea(rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways,
                                                          .inVisibleRect, .cursorUpdate], owner: self)
        addTrackingArea(area)
        tracking = area
    }

    override func cursorUpdate(with event: NSEvent) { applyCursor(at: location(event)) }

    /// Over the picture, this Mac's cursor takes the streamed Mac's live shape (kind 14: the I-beam over
    /// text, the hand over a link), so the pointer moves at this Mac's rate and still looks right.
    private func applyCursor(at point: CGPoint) {
        guard normalized(point, clamped: false) != nil else { NSCursor.arrow.set(); return }
        if let shape = client?.cursorShape, shape.size.width > 0, shape.size.height > 0 {
            if shape.image !== lastCursorShape?.image || cursor == nil {
                let image = shape.image.copy() as! NSImage
                image.size = shape.size
                cursor = NSCursor(image: image, hotSpot: shape.hotspot)
                lastCursorShape = shape
            }
            cursor?.set()
        } else {
            NSCursor.arrow.set()
        }
    }

    // MARK: Mouse

    override func mouseMoved(with event: NSEvent) {
        applyCursor(at: location(event))
        sendPointer(.move, event, clamped: false)
    }
    override func mouseEntered(with event: NSEvent) { applyCursor(at: location(event)) }
    override func mouseExited(with event: NSEvent) { NSCursor.arrow.set() }

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        // ⌃-click is a right click on a Mac: the streamed Mac sees a right click, as it would.
        if event.modifierFlags.contains(.control), !modifierKeysDown.contains(0xE0), !modifierKeysDown.contains(0xE4) {
            sendPointer(.rightDown, event, clamped: false)
            controlClick = true
            return
        }
        sendPointer(.leftDown, event, clamped: false)
    }
    private var controlClick = false
    override func mouseDragged(with event: NSEvent) {
        applyCursor(at: location(event))
        sendPointer(.move, event, clamped: true)
    }
    override func mouseUp(with event: NSEvent) {
        if controlClick { controlClick = false; sendPointer(.rightUp, event, clamped: true); return }
        sendPointer(.leftUp, event, clamped: true)
    }
    override func rightMouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        sendPointer(.rightDown, event, clamped: false)
    }
    override func rightMouseDragged(with event: NSEvent) { sendPointer(.move, event, clamped: true) }
    override func rightMouseUp(with event: NSEvent) { sendPointer(.rightUp, event, clamped: true) }

    // MARK: Scroll

    /// A trackpad's scroll keeps its phases (began, changed, ended) and the system's own momentum after
    /// the fingers lift, so the streamed Mac rubber-bands and coasts as under its own trackpad. A wheel's
    /// notches go as bare scrolls. The deltas are already in the direction this Mac's own Natural
    /// Scrolling setting gives (the content's), which is the direction InputEvent.scroll carries.
    override func scrollWheel(with event: NSEvent) {
        let rect = videoRect
        guard rect.width > 0, rect.height > 0 else { return }
        client?.setOwnPointer(nil, from: .none)
        let here = location(event)
        let phase = event.phase, momentum = event.momentumPhase

        if phase.contains(.began) || phase.contains(.mayBegin) {
            if momentumOpen { endMomentum(at: scrollAnchor ?? here) }
            guard phase.contains(.began) else { return }
            scrollAnchor = here
            if let p = normalized(here, clamped: true) {
                send(.scrollGesture(.began, x: Double(p.x), y: Double(p.y)))
                gestureOpen = true
            }
        }
        if momentum.contains(.began) {
            if let p = normalized(scrollAnchor ?? here, clamped: true) {
                send(.scrollGesture(.momentumBegan, x: Double(p.x), y: Double(p.y)))
                momentumOpen = true
            }
        }

        var dx = event.scrollingDeltaX, dy = event.scrollingDeltaY
        if !event.hasPreciseScrollingDeltas { dx *= 12; dy *= 12 }   // lines to points, as AppKit scrolls them
        let scaled = zoom.unzoomedDelta(CGPoint(x: dx, y: dy))
        let at = (gestureOpen || momentumOpen) ? (scrollAnchor ?? here) : here
        if scaled.x != 0 || scaled.y != 0, let p = normalized(at, clamped: true) {
            send(.scroll(x: Double(p.x), y: Double(p.y), dx: Double(scaled.x / rect.width), dy: Double(scaled.y / rect.height)))
        }

        if phase.contains(.ended) || phase.contains(.cancelled) {
            if gestureOpen, let p = normalized(scrollAnchor ?? here, clamped: true) {
                send(.scrollGesture(.ended, x: Double(p.x), y: Double(p.y)))
            }
            gestureOpen = false
        }
        if momentum.contains(.ended) || momentum.contains(.cancelled) { endMomentum(at: scrollAnchor ?? here) }
    }

    private func endMomentum(at point: CGPoint) {
        guard momentumOpen else { return }
        momentumOpen = false
        if let p = normalized(point, clamped: true) {
            send(.scrollGesture(.momentumEnded, x: Double(p.x), y: Double(p.y)))
        }
    }

    // MARK: Zoom (pinch on this Mac's trackpad)

    override func magnify(with event: NSEvent) {
        guard let model = zoomModel else { return }
        var z = model.zoom
        let p = location(event)
        z.pinch(factor: 1 + event.magnification, from: p, to: p, in: bounds.size)
        if event.phase.contains(.ended) || event.phase.contains(.cancelled) { z.settle() }
        model.set(z)
    }

    override func smartMagnify(with event: NSEvent) {
        guard let model = zoomModel else { return }
        var z = model.zoom
        if z.isZoomed { z.reset() } else {
            let p = location(event)
            z.pinch(factor: 2, from: p, to: p, in: bounds.size)
            z.settle()
        }
        model.set(z)
    }

    // MARK: Keys

    /// Whether this Mac's characters go as keys: the streamed Mac repeats a held key (its window list
    /// says `keyRepeat`), and the input source here types directly (a keyboard layout, not an input
    /// method that composes, such as Pinyin or Kana). Then the Mac's own layout and dead keys apply, as
    /// on an iPad's hardware keyboard (KeyTyping.keys upstream).
    private var macTypesKeys: Bool {
        guard KeyTyping.macRepeats(keyRepeat: client?.hostKeyRepeat), marked.length == 0 else { return false }
        return InputSource.typesDirectly
    }

    override func keyDown(with event: NSEvent) {
        guard client?.connected == true else { return }
        let usage = HIDUsage.of(keyCode: event.keyCode)
        let modifiers = Self.wireModifiers(event.modifierFlags)
        let shortcut = modifiers & KeyModifiers.shortcutMakers.rawValue != 0
        // An input method composing: every key is its own until it is chosen.
        if marked.length > 0 { interpretKeyEvents([event]); return }
        if let usage, shortcut || ForwardedKeys.keyUsages.contains(usage)
            || (ForwardedKeys.shiftedKeyUsages.contains(usage) && modifiers & KeyModifiers.shift.rawValue != 0)
            || (macTypesKeys && ForwardedKeys.characterUsages.contains(usage)) {
            // The Mac repeats a held key between its down and its up; this Mac's own repeats stay here.
            if event.isARepeat, KeyTyping.macRepeats(keyRepeat: client?.hostKeyRepeat) { return }
            client?.setOwnPointer(nil, from: .none)
            keysDown.insert(usage)
            send(.key(hidUsage: usage, down: true, modifiers: ForwardedKeys.carried(usage, modifiers: modifiers)))
            // A Mac from before key repeat: each key is a press of its own. And AppKit never delivers the
            // up of a key pressed with ⌘ held, so a ⌘ shortcut goes as one press, as an iPad sends it;
            // left down, the host would repeat it until the next key.
            if !KeyTyping.macRepeats(keyRepeat: client?.hostKeyRepeat) || modifiers & KeyModifiers.command.rawValue != 0 {
                keysDown.remove(usage)
                send(.key(hidUsage: usage, down: false, modifiers: heldModifiers))
            }
            return
        }
        // The text system: dead keys, input methods, the keypad and anything without a key on the Mac.
        interpretKeyEvents([event])
    }

    override func keyUp(with event: NSEvent) {
        guard let usage = HIDUsage.of(keyCode: event.keyCode), keysDown.remove(usage) != nil else { return }
        send(.key(hidUsage: usage, down: false, modifiers: heldModifiers))
    }

    override func flagsChanged(with event: NSEvent) {
        guard client?.connected == true, let usage = HIDUsage.of(keyCode: event.keyCode),
              KeyModifiers.flag(forKey: usage) != nil else { return }
        let down: Bool
        switch Int(event.keyCode) {
        case kVK_Shift, kVK_RightShift: down = event.modifierFlags.contains(.shift)
        case kVK_Control, kVK_RightControl: down = event.modifierFlags.contains(.control)
        case kVK_Option, kVK_RightOption: down = event.modifierFlags.contains(.option)
        case kVK_Command, kVK_RightCommand: down = event.modifierFlags.contains(.command)
        default: return
        }
        // Each flagsChanged for a key is that key's own transition. With both keys of one modifier, the
        // flag stays set while either is down, so a key that went down here comes up at its next event;
        // a key never seen going down (held as the picture took the keyboard) goes down only with its flag.
        let wasDown = modifierKeysDown.contains(usage)
        guard wasDown || down else { return }
        let nowDown = !wasDown
        if nowDown { modifierKeysDown.insert(usage) } else { modifierKeysDown.remove(usage) }
        send(.key(hidUsage: usage, down: nowDown, modifiers: heldModifiers))
    }

    /// ⌘ shortcuts reach a view through key equivalents before keyDown: while the picture has the
    /// keyboard they go to the Mac, except those with ⌃⌥ held too, which stay Window Sill's.
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        guard window?.firstResponder === self, client?.connected == true, Self.sendShortcuts else {
            return super.performKeyEquivalent(with: event)
        }
        let flags = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
        if flags.contains([.control, .option, .command]) { return super.performKeyEquivalent(with: event) }
        guard event.type == .keyDown else { return false }
        keyDown(with: event)
        return true
    }

    /// The modifiers the modifier keys down hold now, as the wire carries them.
    private var heldModifiers: UInt64 {
        modifierKeysDown.reduce(0) { $0 | (KeyModifiers.flag(forKey: $1)?.rawValue ?? 0) }
    }

    static func wireModifiers(_ flags: NSEvent.ModifierFlags) -> UInt64 {
        // NSEvent's flags share CGEventFlags' bits, as UIKeyModifierFlags do (StreamProtocol's Input.swift).
        UInt64(flags.intersection([.shift, .control, .option, .command, .capsLock]).rawValue)
    }

    /// Every key still down on the Mac comes up: the picture lost the keyboard (another view, another
    /// window, another app), so nothing stays held there.
    func releaseKeys() {
        let mods = modifierKeysDown
        modifierKeysDown = []
        for usage in keysDown { send(.key(hidUsage: usage, down: false, modifiers: 0)) }
        keysDown = []
        for usage in mods { send(.key(hidUsage: usage, down: false, modifiers: 0)) }
        if marked.length > 0 { unmarkText() }
    }

    override func resignFirstResponder() -> Bool {
        releaseKeys()
        return super.resignFirstResponder()
    }

    override func viewWillMove(toWindow newWindow: NSWindow?) {
        super.viewWillMove(toWindow: newWindow)
        NotificationCenter.default.removeObserver(self, name: NSWindow.didResignKeyNotification, object: nil)
        if let newWindow {
            NotificationCenter.default.addObserver(self, selector: #selector(windowResignedKey),
                                                   name: NSWindow.didResignKeyNotification, object: newWindow)
        }
    }

    @objc private func windowResignedKey() { releaseKeys() }

    // MARK: NSTextInputClient: typed text, dead keys and input methods

    func insertText(_ string: Any, replacementRange: NSRange) {
        let text = (string as? NSAttributedString)?.string ?? (string as? String) ?? ""
        marked = NSMutableAttributedString()
        guard !text.isEmpty else { return }
        client?.setOwnPointer(nil, from: .none)
        send(.text(text))
    }

    override func doCommand(by selector: Selector) {
        // The text system's editing commands, as the keys that make them.
        let usage: UInt16?
        switch selector {
        case #selector(deleteBackward(_:)): usage = 0x2A
        case #selector(insertNewline(_:)): usage = 0x28
        case #selector(insertTab(_:)): usage = 0x2B
        case #selector(cancelOperation(_:)): usage = 0x29
        case #selector(deleteForward(_:)): usage = 0x4C
        default: usage = nil
        }
        guard let usage else { return }
        send(.key(hidUsage: usage, down: true, modifiers: heldModifiers))
        send(.key(hidUsage: usage, down: false, modifiers: heldModifiers))
    }

    func setMarkedText(_ string: Any, selectedRange: NSRange, replacementRange: NSRange) {
        if let a = string as? NSAttributedString { marked = NSMutableAttributedString(attributedString: a) }
        else { marked = NSMutableAttributedString(string: (string as? String) ?? "") }
    }

    func unmarkText() {
        let text = marked.string
        marked = NSMutableAttributedString()
        if !text.isEmpty { send(.text(text)) }
        inputContext?.discardMarkedText()
    }

    func selectedRange() -> NSRange { NSRange(location: marked.length, length: 0) }
    func markedRange() -> NSRange { marked.length > 0 ? NSRange(location: 0, length: marked.length) : NSRange(location: NSNotFound, length: 0) }
    func hasMarkedText() -> Bool { marked.length > 0 }
    func attributedSubstring(forProposedRange range: NSRange, actualRange: NSRangePointer?) -> NSAttributedString? { nil }
    func validAttributesForMarkedText() -> [NSAttributedString.Key] { [] }
    func characterIndex(for point: NSPoint) -> Int { 0 }

    /// Where the input method's candidate window goes: under the streamed Mac's pointer, the closest
    /// thing this Mac knows to its caret, else the picture's lower middle.
    func firstRect(forCharacterRange range: NSRange, actualRange: NSRangePointer?) -> NSRect {
        let rect = videoRect
        let anchor = CGRect(x: rect.midX - 1, y: rect.maxY - 40, width: 2, height: 20)
        guard let window else { return .zero }
        return window.convertToScreen(convert(anchor, to: nil))
    }
}

/// The streamed picture's input view, for SwiftUI.
struct StreamInput: NSViewRepresentable {
    let client: StreamClient
    let zoom: StreamZoomModel
    /// A new value hands the keyboard to the picture (a pick in the sidebar, whose list had it).
    var focusRequest = 0

    final class Coordinator { var focusRequest = 0 }
    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> StreamInputView {
        let view = StreamInputView()
        view.client = client
        view.zoomModel = zoom
        context.coordinator.focusRequest = focusRequest
        DispatchQueue.main.async { view.window?.makeFirstResponder(view) }
        return view
    }

    func updateNSView(_ view: StreamInputView, context: Context) {
        view.client = client
        view.zoomModel = zoom
        if context.coordinator.focusRequest != focusRequest {
            context.coordinator.focusRequest = focusRequest
            DispatchQueue.main.async { view.window?.makeFirstResponder(view) }
        }
    }
}

// MARK: - Keys by HID usage

/// This Mac's virtual key codes (Carbon's kVK_*) as the USB HID usages the wire carries: the inverse of
/// the host's own table (KeyStrokes.virtualKeys in Sill for Mac), so every key it answers to has one.
enum HIDUsage {
    static func of(keyCode: UInt16) -> UInt16? { table[keyCode] }

    private static let table: [UInt16: UInt16] = {
        let hidToVirtual: [UInt16: UInt16] = [
            0x04: 0, 0x05: 11, 0x06: 8, 0x07: 2, 0x08: 14, 0x09: 3, 0x0A: 5, 0x0B: 4, 0x0C: 34,
            0x0D: 38, 0x0E: 40, 0x0F: 37, 0x10: 46, 0x11: 45, 0x12: 31, 0x13: 35, 0x14: 12,
            0x15: 15, 0x16: 1, 0x17: 17, 0x18: 32, 0x19: 9, 0x1A: 13, 0x1B: 7, 0x1C: 16, 0x1D: 6,
            0x1E: 18, 0x1F: 19, 0x20: 20, 0x21: 21, 0x22: 23, 0x23: 22, 0x24: 26, 0x25: 28,
            0x26: 25, 0x27: 29,
            0x28: 36, 0x29: 53, 0x2A: 51, 0x2B: 48, 0x2C: 49, 0x2D: 27, 0x2E: 24, 0x2F: 33,
            0x30: 30, 0x31: 42, 0x33: 41, 0x34: 39, 0x35: 50, 0x36: 43, 0x37: 47, 0x38: 44,
            0x3A: 122, 0x3B: 120, 0x3C: 99, 0x3D: 118, 0x3E: 96, 0x3F: 97,
            0x40: 98, 0x41: 100, 0x42: 101, 0x43: 109, 0x44: 103, 0x45: 111,
            0x4A: 115, 0x4B: 116, 0x4C: 117, 0x4D: 119, 0x4E: 121, 0x4F: 124, 0x50: 123, 0x51: 125, 0x52: 126,
            0xE0: 59, 0xE1: 56, 0xE2: 58, 0xE3: 55, 0xE4: 62, 0xE5: 60, 0xE6: 61, 0xE7: 54,
        ]
        var out: [UInt16: UInt16] = [:]
        for (hid, vk) in hidToVirtual { out[vk] = hid }
        return out
    }()
}

/// Whether the keyboard input source selected on this Mac types characters directly (a keyboard layout)
/// rather than through an input method that composes them.
enum InputSource {
    static var typesDirectly: Bool {
        guard let source = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue(),
              let raw = TISGetInputSourceProperty(source, kTISPropertyInputSourceType) else { return true }
        let type = Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
        return type == (kTISTypeKeyboardLayout as String)
    }
}
