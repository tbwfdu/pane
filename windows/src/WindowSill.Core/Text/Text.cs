using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WindowSill.Core.Text;

/// <summary>Text a peer supplies, as a one-line label (Sill's SafeText.swift).</summary>
public static class SafeText
{
    public const int LabelLimit = 64;

    public static string Label(string text, int limit = LabelLimit)
    {
        var sb = new StringBuilder();
        bool pendingSpace = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            if (Rune.IsWhiteSpace(rune) || cat is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (cat is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                continue;
            if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
            sb.Append(rune.ToString());
        }
        var output = sb.ToString();
        var info = new StringInfo(output);
        if (info.LengthInTextElements > limit)
        {
            // By grapheme clusters, so a letter and its marks or an emoji stay whole.
            output = info.SubstringByTextElements(0, limit).TrimEnd(' ');
        }
        return output;
    }
}

/// <summary>A version as tags and the wire write it ("v0.4.0", "1.2.3-beta.1"), compared part by part.</summary>
public sealed class SillVersion : IComparable<SillVersion>, IEquatable<SillVersion>
{
    public IReadOnlyList<int> Components { get; }

    public SillVersion(IEnumerable<int> components)
    {
        var c = components.ToList();
        while (c.Count > 0 && c[^1] == 0) c.RemoveAt(c.Count - 1);
        Components = c;
    }

    public static SillVersion? Parse(string text)
    {
        var s = text.Trim();
        if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V')) s = s[1..];
        int n = 0;
        while (n < s.Length && (char.IsAsciiDigit(s[n]) || s[n] == '.')) n++;
        var prefix = s[..n].TrimEnd('.');
        if (prefix.Length == 0 || !char.IsAsciiDigit(prefix[0])) return null;
        var parts = prefix.Split('.');
        if (parts.Length > 8) return null;
        var numbers = new List<int>();
        foreach (var part in parts)
        {
            if (part.Length is < 1 or > 9 || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var v)) return null;
            numbers.Add(v);
        }
        return new SillVersion(numbers);
    }

    public int CompareTo(SillVersion? other)
    {
        if (other is null) return 1;
        for (int i = 0; i < Math.Max(Components.Count, other.Components.Count); i++)
        {
            int x = i < Components.Count ? Components[i] : 0, y = i < other.Components.Count ? other.Components[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    public bool Equals(SillVersion? other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is SillVersion v && Equals(v);
    public override int GetHashCode() => string.Join('.', Components).GetHashCode();

    public override string ToString()
    {
        var c = Components.ToList();
        while (c.Count < 2) c.Add(0);
        return string.Join('.', c);
    }
}

/// <summary>One address a person typed or a link carried: a host and an optional port.</summary>
public sealed record ParsedAddress(string Host, int? Port, ParsedAddress.HostKind Kind)
{
    public enum HostKind { IPv4, IPv6, Name }

    /// <summary>"host" or "host:port", with an IPv6 address in brackets.</summary>
    public string Text
    {
        get
        {
            var h = Kind == HostKind.IPv6 ? $"[{Host}]" : Host;
            return Port is int p ? $"{h}:{p}" : h;
        }
    }

    public ParsedAddress WithPort(int p) => this with { Port = p };
}

/// <summary>
/// The strict parser for every address taken from a person or a link (AddressParser.swift). Strict
/// because system parsers are lenient in ways that dial the wrong machine ("1.2.3" as 1.2.0.3).
/// </summary>
public static class AddressParser
{
    public enum Failure { None, Empty, Malformed, Zone, IPv4, IPv6, Name, Port, PairingLink }

    public static (ParsedAddress? Address, Failure Failure) Parse(string raw)
    {
        var s = raw.Trim();
        if (s.Length == 0) return (null, Failure.Empty);
        if (s.StartsWith("sill:", StringComparison.OrdinalIgnoreCase)) return (null, Failure.PairingLink);
        foreach (var c in s)
            if (char.IsWhiteSpace(c) || c < 0x20 || c == 0x7F) return (null, Failure.Malformed);
        if (s.Contains('%')) return (null, Failure.Zone);

        if (s.StartsWith('['))
        {
            var close = s.IndexOf(']');
            if (close < 0) return (null, Failure.IPv6);
            var hostPart = s[1..close];
            var rest = s[(close + 1)..];
            string? portPart = null;
            if (rest.Length > 0)
            {
                if (rest[0] != ':') return (null, Failure.Malformed);
                portPart = rest[1..];
            }
            if (IPv6(hostPart) is not { } v6) return (null, Failure.IPv6);
            if (portPart is not null)
                return ParsePort(portPart) is int p ? (v6.WithPort(p), Failure.None) : (null, Failure.Port);
            return (v6, Failure.None);
        }
        int colons = s.Count(c => c == ':');
        if (colons >= 2)
            return IPv6(s) is { } bare ? (bare, Failure.None) : (null, Failure.IPv6);
        string host = s; string? port = null;
        if (colons == 1)
        {
            var i = s.IndexOf(':');
            host = s[..i]; port = s[(i + 1)..];
        }
        var (h, f) = HostOnly(host);
        if (h is null) return (null, f);
        if (port is not null)
            return ParsePort(port) is int p ? (h.WithPort(p), Failure.None) : (null, Failure.Port);
        return (h, Failure.None);
    }

    static (ParsedAddress?, Failure) HostOnly(string h)
    {
        if (h.Length == 0) return (null, Failure.Malformed);
        var body = h.EndsWith('.') ? h[..^1] : h;
        var labels = body.Split('.');
        bool allNumeric = labels.Length > 0 && labels.All(l => l.Length > 0 && l.All(char.IsAsciiDigit));
        if (allNumeric)
        {
            if (h.EndsWith('.') || labels.Length != 4
                || !labels.All(l => (l == "0" || l[0] != '0') && l.Length <= 3 && int.Parse(l, CultureInfo.InvariantCulture) <= 255))
                return (null, Failure.IPv4);
            return (new ParsedAddress(h, null, ParsedAddress.HostKind.IPv4), Failure.None);
        }
        if (AcceptedByInetAton(h)) return (null, Failure.IPv4);
        if (!IsName(h)) return (null, Failure.Name);
        return (new ParsedAddress(h, null, ParsedAddress.HostKind.Name), Failure.None);
    }

    static bool IsName(string h)
    {
        var body = h.EndsWith('.') ? h[..^1] : h;
        if (body.Length is 0 or > 253) return false;
        foreach (var label in body.Split('.'))
        {
            if (label.Length is < 1 or > 63 || label[0] == '-' || label[^1] == '-') return false;
            if (!label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return false;
        }
        return true;
    }

    static ParsedAddress? IPv6(string h)
    {
        if (h.Length == 0 || h.Contains('%')) return null;
        if (!IPAddress.TryParse(h, out var addr) || addr.AddressFamily != AddressFamily.InterNetworkV6) return null;
        // IPAddress.TryParse accepts some forms inet_pton refuses (a scope, brackets); both are excluded above.
        var bytes = addr.GetAddressBytes();
        if (bytes[..10].All(b => b == 0) && bytes[10] == 0xFF && bytes[11] == 0xFF)
            return new ParsedAddress(string.Join('.', bytes[12..]), null, ParsedAddress.HostKind.IPv4);
        return new ParsedAddress(addr.ToString().ToLowerInvariant(), null, ParsedAddress.HostKind.IPv6);
    }

    /// <summary>
    /// inet_aton's grammar: 1 to 4 parts separated by dots, each decimal, octal (leading 0) or hex
    /// (0x), the last part filling the remaining bytes. Anything it would take is a number, not a name.
    /// </summary>
    internal static bool AcceptedByInetAton(string h)
    {
        var parts = h.Split('.');
        if (parts.Length is < 1 or > 4) return false;
        var values = new List<ulong>();
        foreach (var part in parts)
        {
            if (part.Length == 0) return false;
            ulong v;
            if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                var hex = part[2..];
                if (hex.Length == 0) { v = 0; }
                else if (!ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out v)) return false;
            }
            else if (part.Length > 1 && part[0] == '0')
            {
                if (!part.All(c => c is >= '0' and <= '7')) return false;
                try { v = Convert.ToUInt64(part, 8); } catch (OverflowException) { return false; }
            }
            else if (!ulong.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out v)) return false;
            values.Add(v);
        }
        for (int i = 0; i < values.Count - 1; i++) if (values[i] > 255) return false;
        var lastMax = values.Count switch { 1 => 0xFFFFFFFFUL, 2 => 0xFFFFFFUL, 3 => 0xFFFFUL, _ => 0xFFUL };
        return values[^1] <= lastMax;
    }

    static int? ParsePort(string p) =>
        p.Length is > 0 and <= 5 && p.All(char.IsAsciiDigit) && int.TryParse(p, out var v) && v is >= 1 and <= 65535 ? v : null;
}

/// <summary>The detents of Aa, the text size control (TextScale.swift).</summary>
public static class TextScale
{
    public const double Off = 0.25;
    public static readonly double[] Scales = [0.5, 0.75, 1.0, 1.25, 1.5];
    public static double[] Detents(bool offered) => offered ? [Off, .. Scales] : Scales;
    public static double? ScaleAt(double position) => position == Off ? null : position;
    public static double Position(double? scale, bool offered) => scale ?? (offered ? Off : 1.0);

    public static string Title(double position) => position == Off ? "Off" : Number(position) + "×";

    public static string Number(double scale)
    {
        var text = scale.ToString("0.00", CultureInfo.InvariantCulture).TrimEnd('0');
        return text.TrimEnd('.');
    }

    public static bool OffersOff(bool? virtualDisplay, Wire.StreamSource source, bool? onVirtualDisplay)
    {
        if (source is Wire.StreamSource.Window && onVirtualDisplay is bool staged) return !staged;
        return virtualDisplay != true;
    }

    public static bool Selectable(Wire.StreamSource source) => source is Wire.StreamSource.Window;
}

/// <summary>Bitrate presets per 60 fps (HostSettings.swift's QualityPreset).</summary>
public static class QualityPreset
{
    public static readonly (string Name, int Bitrate)[] All =
    [
        ("Low", 4_000_000), ("Efficient", 8_000_000), ("Balanced", 15_000_000), ("High", 25_000_000),
        ("Pro", 40_000_000), ("Ultra", 80_000_000), ("Extreme", 150_000_000),
    ];

    public static string Mbps(int bps) =>
        bps % 1_000_000 == 0 ? (bps / 1_000_000).ToString(CultureInfo.InvariantCulture)
                             : (bps / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture);

    public static string Title(int bitrate) =>
        All.FirstOrDefault(p => p.Bitrate == bitrate) is { Name: not null } p ? $"{p.Name} — {Mbps(bitrate)} Mbps" : $"Custom — {Mbps(bitrate)} Mbps";

    public const string FastLinkNote = "Ultra and Extreme need a wired link or very fast Wi‑Fi; if the picture lags, step down.";
}

/// <summary>The Desktop button (DesktopDisplays.swift, the device side).</summary>
public static class DesktopButton
{
    public const int MaxDots = 6;

    /// <summary>Label "Desktop" or "Desktop 2", and whether a click steps to the next display (kind 47).</summary>
    public static (string Label, bool Steps, string? Counter) For(int? displays, int? current, bool desktopStreams)
    {
        if (displays is not int count || count <= 1 || current is not int n || n < 1 || n > count) return ("Desktop", false, null);
        return ($"Desktop {n}", desktopStreams, desktopStreams ? $"{n}/{count}" : null);
    }
}

/// <summary>A locked Mac (LockedMac in Switcher.swift): why, and the words that cover the stream.</summary>
public static class LockedMac
{
    public enum Why { ScreenLocked, OtherUser }

    public const int ViewGeneration = 1;

    public static Why? WhyOf(Wire.WindowList list) =>
        list.Locked != true ? null : list.OffConsole == true ? Why.OtherUser : Why.ScreenLocked;

    public static bool View(Wire.WindowList list) => list.Locked == true && list.OffConsole == true && list.OffConsoleView == true;

    public static bool Covers(Why? why, bool view) => why == Why.OtherUser && !view;

    public static string Line(string mac, Why why) => why switch
    {
        Why.ScreenLocked => $"{Name(mac)} is locked. Unlock it to see its windows.",
        _ => "Another user started controlling this Mac. Log in to your account to reactivate screen sharing with Sill.",
    };

    public static string Title(string mac, Why why) => why == Why.ScreenLocked ? $"{Name(mac)} is locked" : "Another user started controlling this Mac.";

    public static string? Detail(Why why, bool? paired) => why switch
    {
        Why.ScreenLocked => paired == true
            ? "To unlock it from here, type its password and press Enter. Its windows come back once it is unlocked."
            : "Its windows come back once it is unlocked.",
        _ => "Log in to your account to reactivate screen sharing with Sill.",
    };

    public const string ViewLine = "Your account’s own desktop, not this Mac’s screen. Clicks and keys reach it once your account is back on the screen.";

    static string Name(string mac) => mac.Length == 0 ? "The Mac" : mac;
}

/// <summary>What the connect screen says, and whether to reconnect, when a session ends (GoodbyePolicy.swift).</summary>
public static class GoodbyePolicy
{
    public sealed record Outcome(string Text, bool Reconnect, bool IsNotice);

    public const int MessageLimit = 300;
    const string Device = "PC";

    public static Outcome For(Wire.Goodbye? goodbye, string mac, bool saved)
    {
        if (goodbye is null)
            return new(saved ? $"{mac} disconnected. Window Sill will reconnect when it can reach it." : $"{mac} disconnected. It will reconnect when the Mac is back.", true, false);
        string? Message() => goodbye.Message is { } m && SafeText.Label(m, MessageLimit) is { Length: > 0 } t ? t : null;
        return goodbye.Reason switch
        {
            Wire.Goodbye.Quit => new($"{mac} quit Sill. This {Device} reconnects when it’s back.", true, false),
            Wire.Goodbye.Removed => new($"{mac} removed this {Device}. To use it again, pair it again.", false, false),
            Wire.Goodbye.RemoteOff => new($"{mac} turned off Remote Access.", true, false),
            Wire.Goodbye.InternetOff => new($"{mac} stopped accepting connections from the internet. Connect through your VPN.", true, false),
            Wire.Goodbye.Busy => new($"{mac} is already serving 8 devices.", true, false),
            Wire.Goodbye.PairingRequired => new($"{mac} now asks devices to pair. Click it to pair this {Device}.", false, false),
            Wire.Goodbye.Update => new(Message() ?? $"Update Window Sill on this {Device} to keep using {mac}." +
                (goodbye.MinimumVersion is { } v && SillVersion.Parse(v) is { } floor ? $" It needs version {floor} or later." : ""),
                goodbye.Reconnect == true, true),
            _ => new(Message() ?? (goodbye.Reconnect == true ? $"{mac} closed the connection. Window Sill will reconnect when it can." : $"{mac} closed the connection. Click it to try again."),
                goodbye.Reconnect == true, true),
        };
    }
}
