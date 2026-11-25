using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using WindowSill.Core.Identity;
using WindowSill.Core.Input;

namespace WindowSill.App.Services;

/// <summary>Where Window Sill keeps its files: %LocalAppData%\WindowSill (this user, this PC).</summary>
public static class AppPaths
{
    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowSill");
    public static string DeviceKey => Path.Combine(Root, "device.key");
    public static string SavedMacs => Path.Combine(Root, "saved-macs.json");
    public static string Settings => Path.Combine(Root, "settings.json");
    public static string Log => Path.Combine(Root, "connection.log");
}

/// <summary>
/// The connection log (WindowSill.Core.Diagnostics) in %LocalAppData%\WindowSill\connection.log,
/// started afresh at each launch: dials, TLS, the first messages' kinds and sizes, and why sessions end.
/// </summary>
public static class LogFile
{
    static readonly object gate = new();

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(AppPaths.Log, $"Window Sill {Core.Session.StreamSession.AppVersion}, {Environment.OSVersion}\n");
        }
        catch (IOException) { return; }
        Core.Diagnostics.Line += line =>
        {
            lock (gate)
            {
                try { File.AppendAllText(AppPaths.Log, line + "\n"); } catch (IOException) { }
            }
        };
    }
}

/// <summary>The device key at rest, sealed with DPAPI to this Windows user.</summary>
public sealed class DpapiProtector : ISecretProtector
{
    static readonly byte[] Entropy = "WindowSill device key v1"u8.ToArray();
    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] sealedBytes) => ProtectedData.Unprotect(sealedBytes, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>This PC's own switches (the Settings window's "This PC" group). Never sent to the Mac.</summary>
public sealed class AppSettings
{
    public ModifierLayout ModifierLayout { get; set; } = ModifierLayout.Windows;
    /// <summary>The Windows key reaches the Mac while the picture has the keyboard (a low-level hook, only then).</summary>
    public bool SendWindowsKey { get; set; } = true;
    /// <summary>Text copied on the Mac becomes this PC's clipboard. This PC's is read only on Paste.</summary>
    public bool ShareClipboard { get; set; } = true;
    /// <summary>Dial Macs whose door is plain (a development SillHost without --pairing).</summary>
    public bool AllowDevelopmentHosts { get; set; }
    /// <summary>Keep the display awake while a visible window streams.</summary>
    public bool KeepDisplayAwake { get; set; } = true;
    public bool ShowStats { get; set; }
    /// <summary>Aa per Mac (its Mac ID or name): device points per Mac point; absent is Off.</summary>
    public Dictionary<string, double> TextScale { get; set; } = [];

    static AppSettings? current;
    public static AppSettings Current => current ??= Load();

    static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.Settings))
                return JsonSerializer.Deserialize(File.ReadAllBytes(AppPaths.Settings), AppSettingsJson.Default.AppSettings) ?? new();
        }
        catch (JsonException) { }
        catch (IOException) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.Root);
        File.WriteAllBytes(AppPaths.Settings, JsonSerializer.SerializeToUtf8Bytes(this, AppSettingsJson.Default.AppSettings));
        Changed?.Invoke();
    }

    public static event Action? Changed;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class AppSettingsJson : JsonSerializerContext;

/// <summary>The few Win32 calls WinUI has no API for.</summary>
public static partial class Native
{
    [LibraryImport("user32.dll")]
    public static partial int ShowCursor([MarshalAs(UnmanagedType.Bool)] bool show);

    [Flags]
    public enum ExecutionState : uint { Continuous = 0x80000000, DisplayRequired = 0x00000002, SystemRequired = 0x00000001 }

    [LibraryImport("kernel32.dll")]
    public static partial ExecutionState SetThreadExecutionState(ExecutionState flags);

    [LibraryImport("user32.dll")]
    public static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetMonitorInfo(nint monitor, ref MonitorInfoEx info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);

    /// <summary>The refresh rate of the display a window is on, in Hz; 60 when it cannot be read.</summary>
    public static int RefreshRate(nint hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        if (!GetMonitorInfo(monitor, ref info)) return 60;
        var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
        return EnumDisplaySettings(info.Device, -1 /* ENUM_CURRENT_SETTINGS */, ref mode) && mode.DisplayFrequency > 1 ? (int)mode.DisplayFrequency : 60;
    }

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(nint hwnd);
}

/// <summary>A window's first size, in effective pixels: scaled by its display's DPI and held within the work area.</summary>
public static class WindowSizing
{
    public static void Fit(Microsoft.UI.Windowing.AppWindow window, nint hwnd, double width, double height, double maxFraction = 0.9)
    {
        var scale = Math.Max(1, Native.GetDpiForWindow(hwnd)) / 96.0;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(window.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
        int w = (int)Math.Min(width * scale, area.Width * maxFraction);
        int h = (int)Math.Min(height * scale, area.Height * maxFraction);
        window.MoveAndResize(new Windows.Graphics.RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
    }
}

/// <summary>
/// Keeps the display awake while a visible window streams (the Mac client's display-sleep hold, the
/// iPad's auto-lock hold).
/// </summary>
public static class DisplaySleep
{
    static int holds;

    public static void Hold()
    {
        if (Interlocked.Increment(ref holds) == 1)
            Native.SetThreadExecutionState(Native.ExecutionState.Continuous | Native.ExecutionState.DisplayRequired);
    }

    public static void Release()
    {
        if (Interlocked.Decrement(ref holds) == 0)
            Native.SetThreadExecutionState(Native.ExecutionState.Continuous);
    }
}
