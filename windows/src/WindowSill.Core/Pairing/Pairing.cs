using System.Security.Cryptography;
using System.Text;
using WindowSill.Core.Text;

namespace WindowSill.Core.Pairing;

// Pairing (Sill's Pairing.swift, RemoteIdentity.swift): the typed code, the proofs both sides
// exchange, the Bonjour recognition tag, the sill://pair link, base64url, the SPKI fingerprint and
// the Mac ID. These must match the Swift implementation byte for byte; the tests hold vectors.

/// <summary>base64url without padding (RFC 4648 §5).</summary>
public static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>Null for anything that is not canonical unpadded base64url.</summary>
    public static byte[]? Decode(string text)
    {
        foreach (var c in text)
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')) return null;
        if (text.Length % 4 == 1) return null;
        var s = text.Replace('-', '+').Replace('_', '/');
        s += new string('=', (4 - s.Length % 4) % 4);
        byte[] d;
        try { d = Convert.FromBase64String(s); } catch (FormatException) { return null; }
        return Encode(d) == text ? d : null;
    }
}

/// <summary>The SubjectPublicKeyInfo of a P-256 key and its SHA-256, the fingerprint every pin compares.</summary>
public static class Spki
{
    static readonly byte[] EcPublicKey = [0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01];
    static readonly byte[] Prime256v1 = [0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07];

    /// <summary>SEQUENCE { SEQUENCE { ecPublicKey, prime256v1 }, BIT STRING (0x00 ‖ point) } for a 65-byte point.</summary>
    public static byte[] Der(ReadOnlySpan<byte> point) =>
        Asn.Sequence(Asn.Sequence(Asn.Tlv(0x06, EcPublicKey), Asn.Tlv(0x06, Prime256v1)), Asn.Tlv(0x03, [0x00, .. point]));

    public static byte[] Fingerprint(ReadOnlySpan<byte> point) => SHA256.HashData(Der(point));

    /// <summary>The 65-byte uncompressed point (04 ‖ X ‖ Y) of a P-256 key; null for any other curve.</summary>
    public static byte[]? Point(ECDsa key)
    {
        var p = key.ExportParameters(false);
        if (p.Curve.Oid?.Value != "1.2.840.10045.3.1.7" && p.Curve.Oid?.FriendlyName is not ("nistP256" or "ECDSA_P256" or "prime256v1"))
            return null;
        if (p.Q.X is not { Length: 32 } x || p.Q.Y is not { Length: 32 } y) return null;
        return [0x04, .. x, .. y];
    }

    public static byte[]? Fingerprint(ECDsa key) => Point(key) is { } pt ? Fingerprint(pt) : null;

    /// <summary>The fingerprint of a certificate's key when it is P-256, else null. Nothing else is looked at.</summary>
    public static byte[]? Fingerprint(System.Security.Cryptography.X509Certificates.X509Certificate2 cert)
    {
        try
        {
            using var key = System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions.GetECDsaPublicKey(cert);
            return key is null ? null : Fingerprint(key);
        }
        catch (CryptographicException) { return null; }
    }

    internal static class Asn
    {
        public static byte[] Length(int n)
        {
            if (n < 0x80) return [(byte)n];
            var bytes = new List<byte>();
            for (var v = n; v > 0; v >>= 8) bytes.Insert(0, (byte)(v & 0xFF));
            return [(byte)(0x80 | bytes.Count), .. bytes];
        }
        public static byte[] Tlv(byte tag, ReadOnlySpan<byte> content) => [tag, .. Length(content.Length), .. content];
        public static byte[] Sequence(params byte[][] parts) => Tlv(0x30, parts.SelectMany(p => p).ToArray());
    }
}

/// <summary>Crockford base32 of the fingerprint's first 10 bytes, 16 characters.</summary>
public static class MacId
{
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string Make(ReadOnlySpan<byte> fingerprint)
    {
        if (fingerprint.Length < 10) return "";
        var sb = new StringBuilder(16);
        int buffer = 0, bits = 0;
        foreach (var b in fingerprint[..10])
        {
            buffer = (buffer << 8) | b; bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                sb.Append(Alphabet[(buffer >> bits) & 31]);
            }
            buffer &= (1 << bits) - 1;
        }
        return sb.ToString();
    }

    public static bool IsWellFormed(string text) => text.Length == 16 && text.All(Alphabet.Contains);

    /// <summary>"5KD2Q7": the first characters of the Mac ID, for lists and logs.</summary>
    public static string ShortName(ReadOnlySpan<byte> fingerprint) => Make(fingerprint)[..Math.Min(6, Make(fingerprint).Length)];
}

/// <summary>The 12-digit typed code: 11 random digits, then a Damm check digit.</summary>
public static class PairingCode
{
    static readonly int[,] Table =
    {
        { 0, 3, 1, 7, 5, 9, 8, 6, 4, 2 }, { 7, 0, 9, 2, 1, 5, 4, 8, 6, 3 }, { 4, 2, 0, 6, 8, 7, 1, 3, 5, 9 },
        { 1, 7, 5, 0, 9, 8, 3, 4, 2, 6 }, { 6, 1, 2, 3, 0, 4, 5, 9, 7, 8 }, { 3, 6, 7, 4, 2, 0, 9, 5, 8, 1 },
        { 5, 8, 6, 9, 7, 2, 0, 1, 3, 4 }, { 8, 9, 4, 5, 3, 6, 2, 0, 1, 7 }, { 9, 4, 3, 8, 6, 1, 7, 2, 0, 5 },
        { 2, 5, 8, 1, 4, 3, 6, 7, 9, 0 },
    };

    public const int Length = 12;

    public static int CheckDigit(IEnumerable<int> digits) => digits.Aggregate(0, (interim, d) => Table[interim, d]);

    public enum Problem { None, Length, Typo }

    /// <summary>Spaces, hyphens and no-break spaces removed; exactly 12 ASCII digits; the check digit valid.</summary>
    public static (string? Code, Problem Problem) Check(string input)
    {
        var kept = new string(input.Where(c => c != ' ' && c != '-' && c != ' ').ToArray());
        if (kept.Length != Length || !kept.All(c => c is >= '0' and <= '9')) return (null, Problem.Length);
        if (CheckDigit(kept.Select(c => c - '0')) != 0) return (null, Problem.Typo);
        return (kept, Problem.None);
    }

    /// <summary>"4829 1355 7208".</summary>
    public static string Grouped(string code) =>
        string.Join(' ', Enumerable.Range(0, (code.Length + 3) / 4).Select(i => code.Substring(i * 4, Math.Min(4, code.Length - i * 4))));

    /// <summary>A fresh code (for tests): 11 uniform digits by rejection sampling, then the check digit.</summary>
    public static string Generate()
    {
        var digits = new List<int>();
        while (digits.Count < Length - 1)
            foreach (var b in RandomNumberGenerator.GetBytes(16))
                if (b < 250 && digits.Count < Length - 1) digits.Add(b % 10);
        digits.Add(CheckDigit(digits));
        return string.Concat(digits);
    }
}

/// <summary>
/// The keys and proofs of one pairing exchange. Each side takes the other's fingerprint from the TLS
/// session, never from a message.
/// - Typed path: K = PBKDF2-HMAC-SHA256(12 ASCII digits, "sill-pair-v1" ‖ fp_mac, 600,000 rounds, 32 bytes).
/// - QR path: K = the link's 16-byte secret.
/// - proof_D = HMAC-SHA256(K, "sill-pair-v1 device" ‖ 0x00 ‖ fp_device ‖ fp_mac)
/// - proof_M = HMAC-SHA256(K, "sill-pair-v1 mac" ‖ 0x00 ‖ fp_mac ‖ fp_device)
/// </summary>
public static class PairingProof
{
    public const int Rounds = 600_000;
    const string Label = "sill-pair-v1";

    public static byte[]? CodeKey(string code, ReadOnlySpan<byte> macFingerprint)
    {
        if (code.Length != PairingCode.Length || !code.All(c => c is >= '0' and <= '9')) return null;
        byte[] salt = [.. Encoding.UTF8.GetBytes(Label), .. macFingerprint];
        return Rfc2898DeriveBytes.Pbkdf2(Encoding.ASCII.GetBytes(code), salt, Rounds, HashAlgorithmName.SHA256, 32);
    }

    static byte[] DeviceMessage(ReadOnlySpan<byte> device, ReadOnlySpan<byte> mac) =>
        [.. Encoding.UTF8.GetBytes(Label + " device"), 0, .. device, .. mac];

    static byte[] MacMessage(ReadOnlySpan<byte> mac, ReadOnlySpan<byte> device) =>
        [.. Encoding.UTF8.GetBytes(Label + " mac"), 0, .. mac, .. device];

    public static byte[] DeviceProof(byte[] key, ReadOnlySpan<byte> deviceFingerprint, ReadOnlySpan<byte> macFingerprint) =>
        HMACSHA256.HashData(key, DeviceMessage(deviceFingerprint, macFingerprint));

    public static byte[] MacProof(byte[] key, ReadOnlySpan<byte> macFingerprint, ReadOnlySpan<byte> deviceFingerprint) =>
        HMACSHA256.HashData(key, MacMessage(macFingerprint, deviceFingerprint));

    /// <summary>The device's check of proof_M, in constant time.</summary>
    public static bool IsValidMacProof(ReadOnlySpan<byte> proof, byte[] key, ReadOnlySpan<byte> macFingerprint, ReadOnlySpan<byte> deviceFingerprint) =>
        CryptographicOperations.FixedTimeEquals(proof, MacProof(key, macFingerprint, deviceFingerprint));
}

/// <summary>The Bonjour TXT record's `r`: base64url of nonce(6) ‖ HMAC-SHA256(key, "sill-tag-v1" ‖ nonce)[0..6].</summary>
public static class RecognitionTag
{
    public const string TxtKey = "r";
    const string Label = "sill-tag-v1";

    public static string Make(byte[] recognitionKey, byte[]? nonce = null)
    {
        var p = nonce is { Length: 6 } ? nonce : RandomNumberGenerator.GetBytes(6);
        return Base64Url.Encode([.. p, .. Mac(recognitionKey, p)]);
    }

    public static bool Matches(string tag, byte[] recognitionKey)
    {
        if (Base64Url.Decode(tag) is not { Length: 12 } bytes) return false;
        return CryptographicOperations.FixedTimeEquals(Mac(recognitionKey, bytes[..6]), bytes[6..]);
    }

    static byte[] Mac(byte[] key, ReadOnlySpan<byte> nonce) =>
        HMACSHA256.HashData(key, (byte[])[.. Encoding.UTF8.GetBytes(Label), .. nonce])[..6];
}

/// <summary>The Bonjour TXT record's `p`: how the home door speaks.</summary>
public static class HomeDoorTxt
{
    public const string Key = "p";

    public enum Door { Plain, PairingRequired, Open }

    /// <summary>
    /// No `p`: a plain door. "0": TLS, any device. Any other value, or `p` with no value: TLS,
    /// paired devices only (the safe side). Keys are case-insensitive.
    /// </summary>
    public static Door FromTxt(IReadOnlyDictionary<string, string?> txt)
    {
        string? found = null; bool present = false;
        foreach (var (k, v) in txt)
            if (string.Equals(k, Key, StringComparison.OrdinalIgnoreCase)) { present = true; found = v; break; }
        if (!present) return Door.Plain;
        return found == "0" ? Door.Open : Door.PairingRequired;
    }
}

/// <summary>The QR code's content: sill://pair?v=1&amp;m=&lt;macID&gt;&amp;k=&lt;fp&gt;&amp;s=&lt;secret&gt;&amp;n=&lt;name&gt;&amp;p=&lt;port&gt;&amp;a=&lt;address&gt;…</summary>
public sealed record PairLink(string MacId, byte[] Fingerprint, byte[] Secret, string Name, int Port, IReadOnlyList<ParsedAddress> Addresses)
{
    public const int MaxAddresses = 5;
    public const int NameLimit = 64;

    public enum Failure { None, NotALink, Version, Field, MacIdMismatch, Address }

    public static (PairLink? Link, Failure Failure, string? Detail) Parse(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
            || !uri.Scheme.Equals("sill", StringComparison.OrdinalIgnoreCase)
            || !uri.Host.Equals("pair", StringComparison.OrdinalIgnoreCase)
            || !(uri.AbsolutePath is "" or "/"))
            return (null, Failure.NotALink, null);
        var items = ParseQuery(uri.Query);
        string? Single(string key)
        {
            var values = items.Where(i => i.Key == key).ToList();
            return values.Count == 1 && !string.IsNullOrEmpty(values[0].Value) ? values[0].Value : null;
        }
        if (Single("v") != "1") return (null, Failure.Version, null);
        var m = Single("m");
        if (m is null || !Pairing.MacId.IsWellFormed(m)) return (null, Failure.Field, "m");
        if (Single("k") is not { } k || Base64Url.Decode(k) is not { Length: 32 } fp) return (null, Failure.Field, "k");
        if (Single("s") is not { } s || Base64Url.Decode(s) is not { Length: 16 } secret) return (null, Failure.Field, "s");
        var p = Single("p");
        if (p is null || p.Length > 5 || !p.All(char.IsAsciiDigit) || !int.TryParse(p, out var port) || port is < 1 or > 65535)
            return (null, Failure.Field, "p");
        if (m != Pairing.MacId.Make(fp)) return (null, Failure.MacIdMismatch, null);
        var addresses = new List<ParsedAddress>();
        foreach (var a in items.Where(i => i.Key == "a"))
        {
            if (a.Value is null || AddressParser.Parse(a.Value).Address is not { } parsed) return (null, Failure.Address, a.Value);
            addresses.Add(parsed);
        }
        var name = SafeText.Label(items.FirstOrDefault(i => i.Key == "n").Value ?? "", NameLimit);
        return (new PairLink(m, fp, secret, name.Length == 0 ? "Mac" : name, port, addresses.Take(MaxAddresses).ToList()), Failure.None, null);
    }

    static List<KeyValuePair<string, string?>> ParseQuery(string query)
    {
        var list = new List<KeyValuePair<string, string?>>();
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var key = Uri.UnescapeDataString(eq < 0 ? part : part[..eq]);
            string? value = eq < 0 ? null : Uri.UnescapeDataString(part[(eq + 1)..]);
            list.Add(new(key, value));
        }
        return list;
    }
}
