using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WindowSill.Core.Pairing;

namespace WindowSill.Core.Identity;

/// <summary>
/// Protects the device key at rest. Windows uses DPAPI (current user) in the app; tests use a
/// pass-through. The key never leaves this PC.
/// </summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] sealedBytes);
}

/// <summary>TEST ONLY: no protection.</summary>
public sealed class PlainProtector : ISecretProtector
{
    public byte[] Protect(byte[] plain) => plain;
    public byte[] Unprotect(byte[] sealedBytes) => sealedBytes;
}

/// <summary>
/// This PC's identity for TLS (RemoteIdentity.swift): one P-256 key per install, and a self-signed
/// certificate rebuilt from it at every launch. Trust is the key itself, pinned by the Mac as the
/// SHA-256 of its SubjectPublicKeyInfo; the certificate's names and dates mean nothing.
/// </summary>
public sealed class DeviceIdentity : IDisposable
{
    public ECDsa Key { get; }
    public X509Certificate2 Certificate { get; }
    /// <summary>SHA-256 of the SPKI: this identity's pin.</summary>
    public byte[] Fingerprint { get; }

    DeviceIdentity(ECDsa key)
    {
        Key = key;
        Fingerprint = Spki.Fingerprint(key) ?? throw new CryptographicException("The device key is not P-256.");
        Certificate = MakeCertificate(key);
    }

    public static DeviceIdentity Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <summary>Loads the key at <paramref name="path"/>, or makes and saves one. A key that cannot be read is replaced.</summary>
    public static DeviceIdentity LoadOrCreate(string path, ISecretProtector protector)
    {
        if (File.Exists(path))
        {
            try
            {
                var key = ECDsa.Create();
                key.ImportPkcs8PrivateKey(protector.Unprotect(File.ReadAllBytes(path)), out _);
                return new DeviceIdentity(key);
            }
            catch (CryptographicException) { }
        }
        var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, protector.Protect(fresh.ExportPkcs8PrivateKey()));
        File.Move(tmp, path, overwrite: true);
        return new DeviceIdentity(fresh);
    }

    /// <summary>
    /// Self-signed, ECDSA with SHA-256, a CN of 16 random hex characters that names nothing, valid
    /// from 2026-01-01 to 9999-12-31, as the Swift side makes it. On Windows the key is moved into a
    /// persisted key container through a PKCS#12 round trip: SChannel cannot present an ephemeral key
    /// as a client certificate.
    /// </summary>
    static X509Certificate2 MakeCertificate(ECDsa key)
    {
        var cn = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var request = new CertificateRequest($"CN={cn}", key, HashAlgorithmName.SHA256);
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] = (byte)((serial[0] & 0x7F) | 0x01);
        using var cert = request.Create(new X500DistinguishedName($"CN={cn}"), X509SignatureGenerator.CreateForECDsa(key),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero), serial);
        using var withKey = cert.CopyWithPrivateKey(key);
        if (OperatingSystem.IsWindows())
        {
            var pfx = withKey.Export(X509ContentType.Pkcs12);
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
        }
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
    }

    public void Dispose()
    {
        Certificate.Dispose();
        Key.Dispose();
    }
}
