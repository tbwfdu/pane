using System.Buffers.Binary;

namespace WindowSill.Core.Wire;

/// <summary>
/// Message kinds, as Sill's StreamProtocol numbers them (StreamMessage.swift). Numbers are never
/// reused; a kind this build does not know parses as <see cref="Unknown"/> and is skipped.
/// </summary>
public enum StreamMessageKind : byte
{
    ParameterSets = 0,
    Frame = 1,
    WindowList = 2,
    Thumbnail = 3,
    AppIcon = 4,
    AppList = 5,
    SelectSource = 6,
    LaunchApp = 7,
    Input = 8,
    Viewport = 9,
    Ping = 10,
    Pong = 11,
    ClientStats = 12,
    Tick = 13,
    CursorShape = 14,
    WindowCommand = 15,
    HostSettings = 16,
    ChangeSettings = 17,
    MacInfo = 18,
    PairRequest = 19,
    PairResult = 20,
    PairingWanted = 21,
    Goodbye = 22,
    Hello = 23,
    MacMenu = 24,
    PressMenuItem = 25,
    MacPointer = 26,
    FetchMenu = 27,
    Gesture = 28,
    Clipboard = 32,
    Audio = 43,
    KeyframeRequest = 44,
    NextDisplay = 47,
    Unknown = 255,
}

/// <summary>The 14-byte header, big endian: kind(1) timestamp(8, double) isKeyframe(1) length(4).</summary>
public readonly record struct StreamHeader(StreamMessageKind Kind, double Timestamp, bool IsKeyframe, int PayloadLength);

public static class StreamMessage
{
    public const int HeaderLength = 14;

    /// <summary>Any client → host message. The largest real one is a few hundred bytes.</summary>
    public const int MaxClientPayload = 1 << 20;
    /// <summary>The one message of a pairing connection (kind 19).</summary>
    public const int MaxPairingPayload = 4096;
    /// <summary>A video frame, as a device accepts it (a Retina keyframe is 1–2 MB).</summary>
    public const int MaxFramePayload = 32 << 20;
    /// <summary>Any other host → device message.</summary>
    public const int MaxOtherHostPayload = 4 << 20;

    static readonly HashSet<byte> Known = new(Enum.GetValues<StreamMessageKind>().Select(k => (byte)k));

    public static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    public static byte[] Serialize(StreamMessageKind kind, ReadOnlySpan<byte> payload, double? timestamp = null, bool isKeyframe = false)
    {
        var d = new byte[HeaderLength + payload.Length];
        d[0] = (byte)kind;
        BinaryPrimitives.WriteInt64BigEndian(d.AsSpan(1), BitConverter.DoubleToInt64Bits(timestamp ?? Now()));
        d[9] = isKeyframe ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(10), (uint)payload.Length);
        payload.CopyTo(d.AsSpan(HeaderLength));
        return d;
    }

    public static StreamHeader? ParseHeader(ReadOnlySpan<byte> d)
    {
        if (d.Length < HeaderLength) return null;
        var kind = Known.Contains(d[0]) ? (StreamMessageKind)d[0] : StreamMessageKind.Unknown;
        var ts = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(d[1..]));
        var key = d[9] == 1;
        var len = BinaryPrimitives.ReadUInt32BigEndian(d[10..]);
        // A length past int range can never be accepted; report it as the largest so caps refuse it.
        return new StreamHeader(kind, ts, key, len > int.MaxValue ? int.MaxValue : (int)len);
    }

    /// <summary>The most a device takes for a header of this kind: frames are larger than the rest.</summary>
    public static int CapFor(StreamMessageKind kind) => kind == StreamMessageKind.Frame ? MaxFramePayload : MaxOtherHostPayload;
}

/// <summary>HEVC VPS/SPS/PPS plus the NAL length-prefix size (normally 4).</summary>
public sealed record ParameterSets(int NalUnitHeaderLength, IReadOnlyList<byte[]> Sets)
{
    /// <summary>nalLen(1) count(1) then per set: length(2) bytes.</summary>
    public byte[] Encoded()
    {
        var ms = new MemoryStream();
        ms.WriteByte((byte)NalUnitHeaderLength);
        ms.WriteByte((byte)Sets.Count);
        Span<byte> len = stackalloc byte[2];
        foreach (var s in Sets)
        {
            BinaryPrimitives.WriteUInt16BigEndian(len, (ushort)s.Length);
            ms.Write(len);
            ms.Write(s);
        }
        return ms.ToArray();
    }

    public static ParameterSets? Decode(ReadOnlySpan<byte> d)
    {
        if (d.Length < 2) return null;
        int nal = d[0], count = d[1], offset = 2;
        var sets = new List<byte[]>(count);
        for (int i = 0; i < count; i++)
        {
            if (d.Length < offset + 2) return null;
            int len = BinaryPrimitives.ReadUInt16BigEndian(d[offset..]);
            offset += 2;
            if (d.Length < offset + len) return null;
            sets.Add(d.Slice(offset, len).ToArray());
            offset += len;
        }
        return new ParameterSets(nal, sets);
    }

    public bool SameAs(ParameterSets? other) =>
        other is not null && other.NalUnitHeaderLength == NalUnitHeaderLength && other.Sets.Count == Sets.Count
        && Sets.Zip(other.Sets).All(p => p.First.AsSpan().SequenceEqual(p.Second));
}

/// <summary>Binary image payloads: a key, then the image bytes (Switcher.swift's ImageBlob).</summary>
public static class ImageBlob
{
    /// <summary>windowID(4, BE) + JPEG.</summary>
    public static (uint WindowId, byte[] Jpeg)? DecodeThumbnail(ReadOnlySpan<byte> d)
    {
        if (d.Length <= 4) return null;
        return (BinaryPrimitives.ReadUInt32BigEndian(d), d[4..].ToArray());
    }

    /// <summary>bundleIDLength(2, BE) + bundleID UTF-8 + PNG.</summary>
    public static (string BundleId, byte[] Png)? DecodeIcon(ReadOnlySpan<byte> d)
    {
        if (d.Length <= 2) return null;
        int len = BinaryPrimitives.ReadUInt16BigEndian(d);
        if (d.Length <= 2 + len) return null;
        try
        {
            var id = new System.Text.UTF8Encoding(false, true).GetString(d.Slice(2, len));
            return (id, d[(2 + len)..].ToArray());
        }
        catch (System.Text.DecoderFallbackException) { return null; }
    }
}

/// <summary>The Mac's cursor: hotX, hotY, width, height as Float32 BE (Mac points), then PNG.</summary>
public sealed record CursorShape(float HotX, float HotY, float Width, float Height, byte[] Png)
{
    public static CursorShape? Decode(ReadOnlySpan<byte> d)
    {
        if (d.Length <= 16) return null;
        var f = new float[4];
        for (int i = 0; i < 4; i++) f[i] = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(d[(i * 4)..]));
        return new CursorShape(f[0], f[1], f[2], f[3], d[16..].ToArray());
    }
}
