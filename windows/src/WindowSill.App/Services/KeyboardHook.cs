using System.Runtime.InteropServices;

namespace WindowSill.App.Services;

/// <summary>
/// The Windows key for the Mac. Windows takes it before any app sees it (Start, Win+D, Win+E…), so
/// while the picture has the keyboard and this window is in front, a low-level keyboard hook takes
/// the Windows keys, and any key pressed while one is held, and hands them to the stream instead.
/// Nothing is taken at any other time; Ctrl+Alt+Del, Win+L and Alt+Tab stay Windows' (the first two
/// never reach a hook). Opt out in Settings › This PC.
/// </summary>
public sealed partial class KeyboardHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_L = 0x4C;
    const uint LLKHF_EXTENDED = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    struct KbdLlHookStruct { public uint VkCode, ScanCode, Flags, Time; public nuint ExtraInfo; }

    delegate nint HookProc(int code, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SetWindowsHookEx(int idHook, HookProc proc, nint module, uint threadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern nint GetModuleHandle(string? name);

    readonly HookProc proc;   // kept alive for as long as the hook is installed
    readonly nint window;
    nint hook;
    bool winHeld;

    /// <summary>Whether the stream should take keys now: it has focus, and the setting is on.</summary>
    public Func<bool> Active { get; set; } = () => false;

    /// <summary>A taken key: virtual key, scan code, extended, down. Return value ignored.</summary>
    public event Action<int, uint, bool, bool>? Key;

    public KeyboardHook(nint window)
    {
        this.window = window;
        proc = Callback;
    }

    public void Install()
    {
        if (hook != 0) return;
        hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
    }

    nint Callback(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && Native.GetForegroundWindow() == window && Active())
        {
            var k = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            int msg = (int)wParam;
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool up = msg is WM_KEYUP or WM_SYSKEYUP;
            bool isWin = k.VkCode is VK_LWIN or VK_RWIN;
            if (isWin) winHeld = down || (!up && winHeld);
            // Win+L locks this PC: never taken.
            if ((isWin || winHeld) && !(winHeld && k.VkCode == VK_L) && (down || up))
            {
                Key?.Invoke((int)k.VkCode, k.ScanCode, (k.Flags & LLKHF_EXTENDED) != 0, down);
                return 1;   // swallowed: Windows does not see it
            }
        }
        else if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            if (k.VkCode is VK_LWIN or VK_RWIN && (int)wParam is WM_KEYUP or WM_SYSKEYUP) winHeld = false;
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
    }
}
