using System.Text.Json;
using System.Text.Json.Serialization;
using WindowSill.Core.Pairing;
using WindowSill.Core.Text;
using WindowSill.Core.Wire;

namespace WindowSill.Core.Session;

/// <summary>
/// A Mac this PC paired with (SavedMacs.swift's SavedMac, the fields a Windows client uses). Keyed by
/// its Mac ID; dialed only pinned to its fingerprint.
/// </summary>
public sealed class SavedMac
{
    public string MacId { get; set; } = "";
    /// <summary>base64url SHA-256 of the Mac's SPKI: the pin.</summary>
    public string Fingerprint { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>base64url, 32 bytes, from kind 20: resolves the Bonjour TXT tag.</summary>
    public string RecognitionKey { get; set; } = "";
    public int RemotePort { get; set; } = DefaultRemotePort;
    /// <summary>The Mac's own list (the link's, then kind 18's), in its dial order.</summary>
    public List<MacAddress> Addresses { get; set; } = [];
    /// <summary>Addresses typed on this PC: kept when kind 18 refreshes the Mac's own.</summary>
    public List<MacAddress> TypedAddresses { get; set; } = [];
    public double InfoIssuedAt { get; set; }
    public string? BonjourName { get; set; }
    public DateTimeOffset PairedAt { get; set; }
    public string Method { get; set; } = "";
    public DateTimeOffset? LastConnectedAt { get; set; }
    /// <summary>The Mac removed this PC (goodbye "removed") or refused its key: a click asks to pair again.</summary>
    public bool Revoked { get; set; }

    public const int DefaultRemotePort = 7455;

    [JsonIgnore] public byte[]? FingerprintBytes => Base64Url.Decode(Fingerprint) is { Length: 32 } d ? d : null;
    [JsonIgnore] public byte[]? RecognitionKeyBytes => Base64Url.Decode(RecognitionKey) is { Length: 32 } d ? d : null;

    /// <summary>Every address to dial from afar, the Mac's own first, then the typed ones, without repeats.</summary>
    public IEnumerable<Net.Endpoint> RemoteEndpoints() =>
        Addresses.Concat(TypedAddresses)
            .Select(a => new Net.Endpoint(a.Host, a.Port ?? RemotePort, $"{a.Host} ({a.Via})"))
            .DistinctBy(e => (e.Host.ToLowerInvariant(), e.Port));
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(List<SavedMac>))]
internal partial class SavedMacsJsonContext : JsonSerializerContext;

/// <summary>The saved Macs on disk: one JSON file in this user's local app data.</summary>
public sealed class SavedMacStore(string path)
{
    readonly object gate = new();

    public List<SavedMac> Load()
    {
        lock (gate)
        {
            try
            {
                if (!File.Exists(path)) return [];
                return JsonSerializer.Deserialize(File.ReadAllBytes(path), SavedMacsJsonContext.Default.ListSavedMac) ?? [];
            }
            catch (JsonException) { return []; }
            catch (IOException) { return []; }
        }
    }

    public void Save(IEnumerable<SavedMac> macs)
    {
        lock (gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(macs.ToList(), SavedMacsJsonContext.Default.ListSavedMac));
            File.Move(tmp, path, overwrite: true);
        }
    }

    /// <summary>A record from a checked kind 20 (PairingClient.Verify). A new pairing with the same Mac replaces the old record.</summary>
    public static SavedMac FromPairing(PairResult r, byte[] fingerprint, string method, string fallbackName, string? bonjourName,
                                       PairLink? link = null, ParsedAddress? typed = null)
    {
        var label = SafeText.Label(r.Name ?? fallbackName);
        var mac = new SavedMac
        {
            MacId = r.MacId!, Fingerprint = Base64Url.Encode(fingerprint), Name = label.Length == 0 ? "Mac" : label,
            RecognitionKey = r.RecognitionKey!, BonjourName = bonjourName, PairedAt = DateTimeOffset.UtcNow, Method = method,
        };
        if (link is not null && link.Fingerprint.AsSpan().SequenceEqual(fingerprint))
        {
            mac.RemotePort = link.Port;
            mac.Addresses = link.Addresses.Select(a => new MacAddress { Host = a.Host, Port = a.Port, Kind = "lan", Via = "pairing link" }).ToList();
        }
        if (typed is not null)
        {
            if (typed.Port is int p) mac.RemotePort = p;
            mac.TypedAddresses = [new MacAddress { Host = typed.Host, Port = typed.Port, Kind = "lan", Via = "typed" }];
        }
        return mac;
    }

    /// <summary>
    /// A verified kind 18 refreshes a saved Mac's name, port and addresses, only from the Mac's own
    /// key and only when newer than the one taken (SavedMacs.refreshed).
    /// </summary>
    public static bool Refresh(SavedMac mac, MacInfo info, byte[] signerFingerprint)
    {
        if (mac.FingerprintBytes is not { } pin || !pin.AsSpan().SequenceEqual(signerFingerprint)) return false;
        if (info.IssuedAt <= mac.InfoIssuedAt) return false;
        mac.InfoIssuedAt = info.IssuedAt;
        var name = SafeText.Label(info.Name);
        if (name.Length > 0) mac.Name = name;
        if (info.RemotePort is >= 1 and <= 65535) mac.RemotePort = info.RemotePort;
        mac.Addresses = info.Addresses.Where(a => AddressParser.Parse(a.Host).Address is not null).ToList();
        return true;
    }
}
