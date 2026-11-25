using WindowSill.Core.Wire;

namespace WindowSill.Core.Input;

/// <summary>The modifier bits kind 8 carries (UIKeyModifierFlags, the same positions as CGEventFlags).</summary>
public static class Modifiers
{
    public const ulong CapsLock = 1UL << 16;
    public const ulong Shift = 1UL << 17;
    public const ulong Control = 1UL << 18;
    public const ulong Option = 1UL << 19;
    public const ulong Command = 1UL << 20;
    /// <summary>The three that make shortcuts instead of characters.</summary>
    public const ulong ShortcutMakers = Control | Option | Command;

    /// <summary>The modifier a HID usage is (0xE0–0xE7), or 0 for any other key.</summary>
    public static ulong FlagFor(ushort usage) => usage switch
    {
        0xE0 or 0xE4 => Control,
        0xE1 or 0xE5 => Shift,
        0xE2 or 0xE6 => Option,
        0xE3 or 0xE7 => Command,
        _ => 0,
    };
}

/// <summary>How this PC's modifier keys reach the Mac.</summary>
public enum ModifierLayout
{
    /// <summary>Ctrl is ⌘ (Ctrl+C copies on the Mac), the Windows key is ⌃, Alt is ⌥. The default.</summary>
    Windows,
    /// <summary>As labelled on a Mac keyboard: Ctrl is ⌃, the Windows (⌘) key is ⌘, Alt is ⌥.</summary>
    Mac,
}

/// <summary>Windows virtual-key codes to USB HID usages (Keyboard/Keypad page 0x07).</summary>
public static class HidUsage
{
    /// <summary>
    /// The HID usage of a key, from its virtual key, scan code and extended flag (which tell left
    /// from right for Shift, Ctrl and Alt, and the keypad's Enter from the main one). Null for keys
    /// the Mac has no counterpart for.
    /// </summary>
    public static ushort? FromVirtualKey(int vk, uint scanCode = 0, bool extended = false)
    {
        switch (vk)
        {
            case >= 0x41 and <= 0x5A: return (ushort)(0x04 + vk - 0x41);   // A–Z
            case >= 0x31 and <= 0x39: return (ushort)(0x1E + vk - 0x31);   // 1–9
            case 0x30: return 0x27;                                        // 0
            case 0x0D: return extended ? (ushort)0x58 : (ushort)0x28;      // Enter (keypad Enter is extended)
            case 0x1B: return 0x29;                                        // Escape
            case 0x08: return 0x2A;                                        // Backspace → Delete
            case 0x09: return 0x2B;                                        // Tab
            case 0x20: return 0x2C;                                        // Space
            case 0xBD: return 0x2D;                                        // - _
            case 0xBB: return 0x2E;                                        // = +
            case 0xDB: return 0x2F;                                        // [ {
            case 0xDD: return 0x30;                                        // ] }
            case 0xDC: return 0x31;                                        // \ |
            case 0xBA: return 0x33;                                        // ; :
            case 0xDE: return 0x34;                                        // ' "
            case 0xC0: return 0x35;                                        // ` ~
            case 0xBC: return 0x36;                                        // , <
            case 0xBE: return 0x37;                                        // . >
            case 0xBF: return 0x38;                                        // / ?
            case 0x14: return 0x39;                                        // Caps Lock
            case >= 0x70 and <= 0x7B: return (ushort)(0x3A + vk - 0x70);   // F1–F12
            case >= 0x7C and <= 0x87: return (ushort)(0x68 + vk - 0x7C);   // F13–F24
            case 0x2C: return 0x46;                                        // Print Screen
            case 0x91: return 0x47;                                        // Scroll Lock
            case 0x13: return 0x48;                                        // Pause
            case 0x2D: return 0x49;                                        // Insert (Help on a Mac)
            case 0x24: return 0x4A;                                        // Home
            case 0x21: return 0x4B;                                        // Page Up
            case 0x2E: return 0x4C;                                        // Delete → Forward Delete
            case 0x23: return 0x4D;                                        // End
            case 0x22: return 0x4E;                                        // Page Down
            case 0x27: return 0x4F;                                        // Right
            case 0x25: return 0x50;                                        // Left
            case 0x28: return 0x51;                                        // Down
            case 0x26: return 0x52;                                        // Up
            case 0x90: return 0x53;                                        // Num Lock → Clear
            case 0x6F: return 0x54;                                        // Keypad /
            case 0x6A: return 0x55;                                        // Keypad *
            case 0x6D: return 0x56;                                        // Keypad -
            case 0x6B: return 0x57;                                        // Keypad +
            case >= 0x61 and <= 0x69: return (ushort)(0x59 + vk - 0x61);   // Keypad 1–9
            case 0x60: return 0x62;                                        // Keypad 0
            case 0x6E: return 0x63;                                        // Keypad .
            case 0xE2: return 0x64;                                        // the ISO key left of Z
            case 0x5D: return 0x65;                                        // Menu (Application)
            case 0xAD: return 0x7F;                                        // Mute
            case 0xAF: return 0x80;                                        // Volume Up
            case 0xAE: return 0x81;                                        // Volume Down
            // Modifiers: the generic codes need the scan code or the extended flag for their side.
            case 0xA0: return 0xE1;
            case 0xA1: return 0xE5;
            case 0x10: return scanCode == 0x36 ? (ushort)0xE5 : (ushort)0xE1;   // Shift
            case 0xA2: return 0xE0;
            case 0xA3: return 0xE4;
            case 0x11: return extended ? (ushort)0xE4 : (ushort)0xE0;           // Ctrl
            case 0xA4: return 0xE2;
            case 0xA5: return 0xE6;
            case 0x12: return extended ? (ushort)0xE6 : (ushort)0xE2;           // Alt
            case 0x5B: return 0xE3;                                              // Left Windows
            case 0x5C: return 0xE7;                                              // Right Windows
            default: return null;
        }
    }

    /// <summary>
    /// The modifier the Mac sees for a physical one under <paramref name="layout"/>. In the Windows
    /// layout Ctrl and the Windows key swap places, so Ctrl+C is ⌘C on the Mac.
    /// </summary>
    public static ushort Remap(ushort usage, ModifierLayout layout)
    {
        if (layout == ModifierLayout.Mac) return usage;
        return usage switch
        {
            0xE0 => 0xE3, 0xE4 => 0xE7,   // Ctrl → ⌘
            0xE3 => 0xE0, 0xE7 => 0xE4,   // Windows → ⌃
            _ => usage,
        };
    }

    /// <summary>Keys that are never characters: they go as keys even to a Mac from before key repeat.</summary>
    public static bool IsNonCharacter(ushort usage) =>
        usage is 0x28 or 0x29 or 0x2A or 0x2B or 0x39 or (>= 0x3A and <= 0x52) or 0x58 or (>= 0x68 and <= 0x73) or 0x65 or (>= 0x7F and <= 0x81);
}

/// <summary>
/// This PC's keyboard as the Mac should see it (StreamInputView.swift's keyDown, keyUp and
/// flagsChanged, for Windows key events). A Mac that repeats held keys (`WindowList.keyRepeat` 1)
/// gets every key by HID usage with its real down and up, and this PC's own repeats are dropped;
/// an older Mac gets shortcuts and non-character keys as single presses, and characters through
/// the text path (<see cref="Text"/>).
/// </summary>
public sealed class KeyboardTranslator
{
    readonly HashSet<ushort> modifiersDown = [];
    readonly HashSet<ushort> keysDown = [];

    public ModifierLayout Layout { get; set; } = ModifierLayout.Windows;
    /// <summary>`WindowList.keyRepeat` from the Mac: 1 or more when it repeats a held key itself.</summary>
    public int? HostKeyRepeat { get; set; }

    bool MacRepeats => (HostKeyRepeat ?? 0) >= 1;

    public ulong HeldModifiers => modifiersDown.Aggregate(0UL, (m, u) => m | Modifiers.FlagFor(u));

    /// <summary>
    /// A key went down. Returns the events to send and whether the key is handled (true: the text
    /// path must not also type its character).
    /// </summary>
    public (IReadOnlyList<InputEvent> Events, bool Handled) KeyDown(int vk, uint scanCode, bool extended, bool isRepeat)
    {
        if (HidUsage.FromVirtualKey(vk, scanCode, extended) is not ushort physical) return ([], false);
        var usage = HidUsage.Remap(physical, Layout);
        if (Modifiers.FlagFor(usage) != 0)
        {
            if (!modifiersDown.Add(usage)) return ([], true);   // the OS repeats a held modifier
            return ([new InputEvent.Key(usage, true, HeldModifiers)], true);
        }
        var mods = HeldModifiers;
        bool shortcut = (mods & Modifiers.ShortcutMakers) != 0;
        if (MacRepeats)
        {
            if (isRepeat && keysDown.Contains(usage)) return ([], true);   // the Mac repeats it itself
            keysDown.Add(usage);
            return ([new InputEvent.Key(usage, true, mods)], true);
        }
        if (shortcut || HidUsage.IsNonCharacter(usage))
        {
            // A Mac from before key repeat: each key is a press of its own.
            return ([new InputEvent.Key(usage, true, mods), new InputEvent.Key(usage, false, mods)], true);
        }
        return ([], false);   // a character: the text path types it
    }

    public IReadOnlyList<InputEvent> KeyUp(int vk, uint scanCode, bool extended)
    {
        if (HidUsage.FromVirtualKey(vk, scanCode, extended) is not ushort physical) return [];
        var usage = HidUsage.Remap(physical, Layout);
        if (Modifiers.FlagFor(usage) != 0)
            return modifiersDown.Remove(usage) ? [new InputEvent.Key(usage, false, HeldModifiers)] : [];
        return keysDown.Remove(usage) ? [new InputEvent.Key(usage, false, HeldModifiers)] : [];
    }

    /// <summary>
    /// A character from the text path (an older Mac, or an input method's result). Control
    /// characters are left to the key path, except the three kind 8's text maps to keys.
    /// </summary>
    public InputEvent? Text(string text)
    {
        if (text.Length == 0) return null;
        if ((HeldModifiers & Modifiers.ShortcutMakers) != 0) return null;
        if (text.All(c => char.IsControl(c) && c is not ('\n' or '\t' or '\b'))) return null;
        return new InputEvent.Text(text.Replace("\r\n", "\n").Replace('\r', '\n'));
    }

    /// <summary>Everything held goes up: the stream lost the keyboard (focus moved, the window deactivated).</summary>
    public IReadOnlyList<InputEvent> ReleaseAll()
    {
        var events = keysDown.Select(u => (InputEvent)new InputEvent.Key(u, false, 0)).ToList();
        events.AddRange(modifiersDown.Select(u => (InputEvent)new InputEvent.Key(u, false, 0)));
        keysDown.Clear();
        modifiersDown.Clear();
        return events;
    }
}

/// <summary>Mouse and wheel to kind 8, in the streamed frame's fractions.</summary>
public static class PointerMath
{
    /// <summary>
    /// Where a frame of <paramref name="frameWidth"/>×<paramref name="frameHeight"/> sits when drawn
    /// uniformly (letterboxed) in a view of <paramref name="viewWidth"/>×<paramref name="viewHeight"/>.
    /// </summary>
    public static (double X, double Y, double Width, double Height) FittedRect(double viewWidth, double viewHeight, double frameWidth, double frameHeight)
    {
        if (frameWidth <= 0 || frameHeight <= 0 || viewWidth <= 0 || viewHeight <= 0) return (0, 0, viewWidth, viewHeight);
        var scale = Math.Min(viewWidth / frameWidth, viewHeight / frameHeight);
        double w = frameWidth * scale, h = frameHeight * scale;
        return ((viewWidth - w) / 2, (viewHeight - h) / 2, w, h);
    }

    /// <summary>A view point as frame fractions; null outside the frame unless clamped (a drag that leaves it).</summary>
    public static (double X, double Y)? Normalize(double x, double y, (double X, double Y, double Width, double Height) rect, bool clamp)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return null;
        double fx = (x - rect.X) / rect.Width, fy = (y - rect.Y) / rect.Height;
        if (clamp) return (Math.Clamp(fx, 0, 1), Math.Clamp(fy, 0, 1));
        if (fx < 0 || fx > 1 || fy < 0 || fy > 1) return null;
        return (fx, fy);
    }

    /// <summary>One wheel notch (120) as device points of scrolling: three lines of 16 points.</summary>
    public const double PointsPerNotch = 48;

    /// <summary>
    /// A wheel delta as kind 8's scroll fractions. Windows: a positive vertical delta scrolls up (the
    /// content moves down, which is kind 8's positive dy); a positive horizontal delta scrolls right
    /// (the content moves left, negative dx).
    /// </summary>
    public static (double Dx, double Dy) WheelToScroll(int delta, bool horizontal, double rectWidth, double rectHeight)
    {
        var points = delta / 120.0 * PointsPerNotch;
        return horizontal ? (-points / Math.Max(rectWidth, 1), 0) : (0, points / Math.Max(rectHeight, 1));
    }
}
