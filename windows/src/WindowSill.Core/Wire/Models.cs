using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowSill.Core.Wire;

// The JSON payloads of Sill's wire (Switcher.swift, HostSettings.swift, Compatibility.swift,
// Remote.swift, MacMenu.swift, Pointer.swift, Clipboard.swift, Viewport.swift, Gesture.swift).
// Rules carried over from HostSettings.swift: property names are the JSON keys (camelCase here),
// optional fields are left out when null (Swift's synthesized Codable writes no nil key), and
// unknown keys are ignored, so either side can add fields.

// MARK: Enums with associated values, in Swift Codable's shape

/// <summary>
/// What the host streams. Swift encodes it as <c>{"none":{}}</c>, <c>{"desktop":{}}</c> or
/// <c>{"window":{"_0":42}}</c>.
/// </summary>
[JsonConverter(typeof(StreamSourceConverter))]
public abstract record StreamSource
{
    public sealed record None : StreamSource;
    public sealed record Desktop : StreamSource;
    public sealed record Window(uint Id) : StreamSource;

    public static readonly StreamSource NoneSource = new None();
    public static readonly StreamSource DesktopSource = new Desktop();
    public static StreamSource OfWindow(uint id) => new Window(id);
}

public sealed class StreamSourceConverter : JsonConverter<StreamSource>
{
    public override StreamSource? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("StreamSource: not an object");
        foreach (var p in root.EnumerateObject())
        {
            switch (p.Name)
            {
                case "none": return StreamSource.NoneSource;
                case "desktop": return StreamSource.DesktopSource;
                case "window":
                    return new StreamSource.Window(p.Value.GetProperty("_0").GetUInt32());
            }
        }
        throw new JsonException("StreamSource: unknown case");
    }

    public override void Write(Utf8JsonWriter w, StreamSource value, JsonSerializerOptions options)
    {
        w.WriteStartObject();
        switch (value)
        {
            case StreamSource.Window win:
                w.WriteStartObject("window"); w.WriteNumber("_0", win.Id); w.WriteEndObject(); break;
            case StreamSource.Desktop:
                w.WriteStartObject("desktop"); w.WriteEndObject(); break;
            default:
                w.WriteStartObject("none"); w.WriteEndObject(); break;
        }
        w.WriteEndObject();
    }
}

public static class PointerAction
{
    public const string Move = "move", LeftDown = "leftDown", LeftUp = "leftUp", RightDown = "rightDown", RightUp = "rightUp";
}

public static class ScrollPhase
{
    public const string Began = "began", Ended = "ended", MomentumBegan = "momentumBegan", MomentumEnded = "momentumEnded";
}

/// <summary>
/// Client → host input (kind 8). Positions are fractions of the streamed frame (0…1). Swift's shape:
/// <c>{"pointer":{"_0":"move","x":0.5,"y":0.5}}</c>, <c>{"scroll":{"x":..,"y":..,"dx":..,"dy":..}}</c>,
/// <c>{"text":{"_0":"hi"}}</c>, <c>{"scrollGesture":{"_0":"began","x":..,"y":..}}</c>,
/// <c>{"key":{"hidUsage":4,"down":true,"modifiers":0}}</c>.
/// </summary>
[JsonConverter(typeof(InputEventConverter))]
public abstract record InputEvent
{
    public sealed record Pointer(string Action, double X, double Y) : InputEvent;
    /// <summary>dx/dy: fractions of the frame the content moves; positive dy moves content down.</summary>
    public sealed record Scroll(double X, double Y, double Dx, double Dy) : InputEvent;
    public sealed record Text(string Value) : InputEvent;
    public sealed record ScrollGesture(string Phase, double X, double Y) : InputEvent;
    /// <summary>A key by USB HID usage with UIKeyModifierFlags bits (shift 1&lt;&lt;17 … command 1&lt;&lt;20).</summary>
    public sealed record Key(ushort HidUsage, bool Down, ulong Modifiers) : InputEvent;
}

public sealed class InputEventConverter : JsonConverter<InputEvent>
{
    public override InputEvent? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            var v = p.Value;
            switch (p.Name)
            {
                case "pointer": return new InputEvent.Pointer(v.GetProperty("_0").GetString()!, v.GetProperty("x").GetDouble(), v.GetProperty("y").GetDouble());
                case "scroll": return new InputEvent.Scroll(v.GetProperty("x").GetDouble(), v.GetProperty("y").GetDouble(), v.GetProperty("dx").GetDouble(), v.GetProperty("dy").GetDouble());
                case "text": return new InputEvent.Text(v.GetProperty("_0").GetString()!);
                case "scrollGesture": return new InputEvent.ScrollGesture(v.GetProperty("_0").GetString()!, v.GetProperty("x").GetDouble(), v.GetProperty("y").GetDouble());
                case "key": return new InputEvent.Key(v.GetProperty("hidUsage").GetUInt16(), v.GetProperty("down").GetBoolean(), v.GetProperty("modifiers").GetUInt64());
            }
        }
        throw new JsonException("InputEvent: unknown case");
    }

    public override void Write(Utf8JsonWriter w, InputEvent value, JsonSerializerOptions options)
    {
        w.WriteStartObject();
        switch (value)
        {
            case InputEvent.Pointer p:
                w.WriteStartObject("pointer"); w.WriteString("_0", p.Action); w.WriteNumber("x", p.X); w.WriteNumber("y", p.Y); w.WriteEndObject(); break;
            case InputEvent.Scroll s:
                w.WriteStartObject("scroll"); w.WriteNumber("x", s.X); w.WriteNumber("y", s.Y); w.WriteNumber("dx", s.Dx); w.WriteNumber("dy", s.Dy); w.WriteEndObject(); break;
            case InputEvent.Text t:
                w.WriteStartObject("text"); w.WriteString("_0", t.Value); w.WriteEndObject(); break;
            case InputEvent.ScrollGesture g:
                w.WriteStartObject("scrollGesture"); w.WriteString("_0", g.Phase); w.WriteNumber("x", g.X); w.WriteNumber("y", g.Y); w.WriteEndObject(); break;
            case InputEvent.Key k:
                w.WriteStartObject("key"); w.WriteNumber("hidUsage", k.HidUsage); w.WriteBoolean("down", k.Down); w.WriteNumber("modifiers", k.Modifiers); w.WriteEndObject(); break;
            default: throw new JsonException("InputEvent: unknown case");
        }
        w.WriteEndObject();
    }
}

// MARK: The catalog

public sealed record WindowInfo(uint Id, string Title, string AppName, string BundleId, int Width, int Height)
{
    [JsonPropertyName("bundleID")] public string BundleId { get; init; } = BundleId;
}

public sealed record AppInfo(string Name, string BundleId)
{
    [JsonPropertyName("bundleID")] public string BundleId { get; init; } = BundleId;
}

public sealed class WindowList
{
    public string MacName { get; set; } = "";
    public List<WindowInfo> Windows { get; set; } = [];
    public StreamSource Active { get; set; } = StreamSource.NoneSource;
    [JsonPropertyName("launchID")] public string? LaunchId { get; set; }
    public string? HostVersion { get; set; }
    public int? Protocol { get; set; }
    public int? Gestures { get; set; }
    public int? Clipboard { get; set; }
    public int? KeyRepeat { get; set; }
    public int? DesktopDisplays { get; set; }
    public int? DesktopDisplay { get; set; }
    public List<string>? DesktopDisplayNames { get; set; }
    public bool? Locked { get; set; }
    public bool? OffConsole { get; set; }
    public bool? OffConsoleView { get; set; }
}

public sealed record LaunchApp([property: JsonPropertyName("bundleID")] string BundleId);

public static class WindowAction
{
    public const string Close = "close", Minimize = "minimize", FullScreen = "fullScreen";
}

public sealed record WindowCommand(uint Id, string Action);

// MARK: The device's own reports

public sealed class Hello
{
    public string? AppVersion { get; set; }
    public string? Build { get; set; }
    public int? Protocol { get; set; }
    public string? Device { get; set; }
    /// <summary>Codecs of the Mac's sound this device plays. Null: none, so the host sends no kind 43.</summary>
    public List<string>? Audio { get; set; }
    public int? OffConsoleView { get; set; }
}

public sealed class Viewport
{
    public double Width { get; set; }
    public double Height { get; set; }
    /// <summary>Device points per Mac point for text; null leaves the Mac window alone (left out of the JSON).</summary>
    public double? Scale { get; set; }
    public bool? LocalCursor { get; set; }
    public int? Fps { get; set; }

    /// <summary>ViewportBounds.held: each side 1…16384, a scale 0.25…4; null while a side is not positive.</summary>
    public static Viewport? Held(double width, double height, double? scale, int? fps)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return null;
        return new Viewport
        {
            Width = Math.Clamp(width, 1, 16384),
            Height = Math.Clamp(height, 1, 16384),
            Scale = scale is double s && double.IsFinite(s) && s > 0 ? Math.Clamp(s, 0.25, 4) : null,
            Fps = fps,
        };
    }
}

public sealed class ClientStats
{
    public int Fps { get; set; }
    public int FrameAgeMs { get; set; }
    public int RttMs { get; set; }
    public string Device { get; set; } = "";
    public int? FrameAgeMaxMs { get; set; }
    public int? RttMaxMs { get; set; }
}

// MARK: Settings (kinds 16, 17)

public sealed class StreamSettings
{
    // Swift's key is "maxFPS"; camelCase of MaxFps would be "maxFps".
    [JsonPropertyName("maxFPS")] public int MaxFps { get; set; }
    public int Bitrate { get; set; }
    public double CaptureScale { get; set; }
    public bool PrioritizeSpeed { get; set; }
    public bool VirtualDisplay { get; set; }
    public bool? DirectWireless { get; set; }
    public bool? SendAudio { get; set; }
}

public sealed class RunningStream
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public int Mbps { get; set; }
    public bool OnVirtualDisplay { get; set; }
}

public sealed class AwayQuality
{
    public int HomeBitrate { get; set; }
    public double HomeCaptureScale { get; set; }
    public int AwayBitrate { get; set; }
    public double AwayCaptureScale { get; set; }
    public bool ThisConnectionAway { get; set; }
    public bool AwayRunning { get; set; }
}

public sealed class LinkReport
{
    public string State { get; set; } = "";
    public int WithheldPerSecond { get; set; }
    public int Bitrate { get; set; }
    public int? CarriedKbps { get; set; }
    public int? SuggestedBitrate { get; set; }
    public double? SuggestedCaptureScale { get; set; }
    [JsonIgnore] public bool IsBehind => State == "behind";
}

public sealed class HostSettingsState
{
    public StreamSettings Settings { get; set; } = new();
    public bool Persistent { get; set; }
    public bool VirtualDisplayAvailable { get; set; }
    public string? VirtualDisplayNote { get; set; }
    public bool SoftwareEncoder { get; set; }
    public RunningStream? Stream { get; set; }
    public int? Answering { get; set; }
    public AwayQuality? Away { get; set; }
    public LinkReport? Link { get; set; }
    public string? AudioNote { get; set; }
    public bool? SessionPaired { get; set; }
}

public sealed class HostSettingsChange
{
    public int? Token { get; set; }
    [JsonPropertyName("maxFPS")] public int? MaxFps { get; set; }
    public int? Bitrate { get; set; }
    public double? CaptureScale { get; set; }
    public bool? PrioritizeSpeed { get; set; }
    public bool? VirtualDisplay { get; set; }
    public bool? DirectWireless { get; set; }
    public bool? SendAudio { get; set; }
}

// MARK: Remote access and pairing (kinds 18–22)

public sealed class MacAddress
{
    public string Host { get; set; } = "";
    public int? Port { get; set; }
    public string Kind { get; set; } = "";
    public string Via { get; set; } = "";
}

public sealed class MacInfo
{
    public int V { get; set; } = 1;
    [JsonPropertyName("macID")] public string MacId { get; set; } = "";
    public string Name { get; set; } = "";
    public double IssuedAt { get; set; }
    public bool RemoteAccess { get; set; }
    public int RemotePort { get; set; }
    public bool Internet { get; set; }
    public List<MacAddress> Addresses { get; set; } = [];
}

public sealed class SignedMacInfo
{
    public string Info { get; set; } = "";
    public string Key { get; set; } = "";
    public string Sig { get; set; } = "";
}

public sealed class PairRequest
{
    public const string Qr = "qr", Code = "code", Ask = "ask", Cancel = "cancel";
    public const int Version = 1;

    public int V { get; set; } = Version;
    public string Method { get; set; } = "";
    public string Proof { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Model { get; set; }
    public bool? Cable { get; set; }
}

public sealed class PairResult
{
    public const string ReasonCode = "code", Closed = "closed", Expired = "expired", Stopped = "stopped", Busy = "busy";
    public const string Shown = "shown", OpenOnMac = "openOnMac", LockedReason = "locked";
    public static readonly HashSet<string> KnownReasons = [ReasonCode, Closed, Expired, Stopped, Busy, Shown, OpenOnMac, LockedReason];

    public bool Ok { get; set; }
    public string? Proof { get; set; }
    [JsonPropertyName("macID")] public string? MacId { get; set; }
    public string? Name { get; set; }
    public string? RecognitionKey { get; set; }
    public string? Reason { get; set; }
    public int? TriesLeft { get; set; }
    public double? RetryAfter { get; set; }
    public string? Method { get; set; }
    public string? Message { get; set; }

    /// <summary>The Mac's own words for a refusal whose reason this build does not know.</summary>
    [JsonIgnore]
    public string? UnknownReasonMessage
    {
        get
        {
            if (Ok || (Reason is not null && KnownReasons.Contains(Reason))) return null;
            var text = Text.SafeText.Label(Message ?? "", 300);
            return text.Length == 0 ? null : text;
        }
    }
}

public sealed class Goodbye
{
    public const string Removed = "removed", RemoteOff = "remoteOff", InternetOff = "internetOff", Quit = "quit", Busy = "busy";
    public const string PairingRequired = "pairingRequired", Update = "update", Restarting = "restarting";

    public string Reason { get; set; } = "";
    public string? Message { get; set; }
    public string? MinimumVersion { get; set; }
    public bool? Reconnect { get; set; }
}

// MARK: Menus, pointer, clipboard, gestures

public sealed class MacMenu
{
    public int? Version { get; set; }
    public string? App { get; set; }
    [JsonPropertyName("bundleID")] public string? BundleId { get; set; }
    public List<MacMenuItem>? Menus { get; set; }
    public int? Answering { get; set; }
    public string? Menu { get; set; }
    public List<MacMenuItem>? Items { get; set; }
    public int? More { get; set; }
    public bool? Pressed { get; set; }
    public bool? Stale { get; set; }
    public string? Note { get; set; }
}

public sealed class MacMenuItem
{
    public string? Id { get; set; }
    public string? Title { get; set; }
    public bool? Separator { get; set; }
    public bool? Enabled { get; set; }
    public string? Mark { get; set; }
    public string? Key { get; set; }
    public bool? Submenu { get; set; }
}

public sealed class FetchMenu
{
    public int? Version { get; set; }
    public string? Id { get; set; }
    public string? Title { get; set; }
    public int? Token { get; set; }
}

public sealed class PressMenuItem
{
    public int? Version { get; set; }
    public string? Id { get; set; }
    public string? Title { get; set; }
    public int? Token { get; set; }
}

public sealed class MacPointer
{
    public double? X { get; set; }
    public double? Y { get; set; }
    public bool? Inside { get; set; }
    public int? Seen { get; set; }

    [JsonIgnore]
    public (double X, double Y)? Position =>
        Inside == true && X is double x && Y is double y && double.IsFinite(x) && double.IsFinite(y) ? (x, y) : null;
}

public sealed class ClipboardMessage
{
    /// <summary>The most text either way: 256 KB of UTF-8.</summary>
    public const int MaxTextBytes = 256 * 1024;
    public string? Text { get; set; }
    public byte[]? Image { get; set; }
    public bool? Stop { get; set; }
}

public sealed class TrackpadGesture
{
    public const string SwipeUp = "swipeUp", SwipeDown = "swipeDown", SwipeLeft = "swipeLeft", SwipeRight = "swipeRight", Pinch = "pinch", Spread = "spread";
    public string Gesture { get; set; } = "";
    public int? Fingers { get; set; }
}

// MARK: Serialization

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(StreamSource))]
[JsonSerializable(typeof(InputEvent))]
[JsonSerializable(typeof(WindowList))]
[JsonSerializable(typeof(List<AppInfo>))]
[JsonSerializable(typeof(LaunchApp))]
[JsonSerializable(typeof(WindowCommand))]
[JsonSerializable(typeof(Hello))]
[JsonSerializable(typeof(Viewport))]
[JsonSerializable(typeof(ClientStats))]
[JsonSerializable(typeof(HostSettingsState))]
[JsonSerializable(typeof(HostSettingsChange))]
[JsonSerializable(typeof(MacInfo))]
[JsonSerializable(typeof(SignedMacInfo))]
[JsonSerializable(typeof(PairRequest))]
[JsonSerializable(typeof(PairResult))]
[JsonSerializable(typeof(Goodbye))]
[JsonSerializable(typeof(MacMenu))]
[JsonSerializable(typeof(FetchMenu))]
[JsonSerializable(typeof(PressMenuItem))]
[JsonSerializable(typeof(MacPointer))]
[JsonSerializable(typeof(ClipboardMessage))]
[JsonSerializable(typeof(TrackpadGesture))]
internal partial class WireJsonContext : JsonSerializerContext;

/// <summary>JSON payloads. Everything here is small and infrequent; frames never go through JSON.</summary>
public static class WireJson
{
    public static byte[] Encode<T>(T value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)WireJsonContext.Default.GetTypeInfo(typeof(T))!);

    /// <summary>Null when the payload does not decode, as Swift's Wire.decode.</summary>
    public static T? Decode<T>(ReadOnlySpan<byte> data) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(data, (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)WireJsonContext.Default.GetTypeInfo(typeof(T))!);
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (FormatException) { return null; }
    }
}
