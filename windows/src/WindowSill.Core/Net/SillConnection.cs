using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using WindowSill.Core.Identity;
using WindowSill.Core.Pairing;
using WindowSill.Core.Wire;

namespace WindowSill.Core.Net;

/// <summary>How a connection speaks to the Mac's door (DiscoveryPolicy.HomeTrust and RemoteTLS).</summary>
public abstract record Trust
{
    /// <summary>A plain door (no `p` in the TXT record): TCP, no TLS. Only a development host.</summary>
    public sealed record Plain : Trust;
    /// <summary>TLS 1.3, the Mac's key pinned to this fingerprint.</summary>
    public sealed record Pinned(byte[] Fingerprint) : Trust;
    /// <summary>TLS 1.3, any P-256 key: an unsaved Mac on an open door, an ask, the typed pairing path.</summary>
    public sealed record AnyKey : Trust;
}

public sealed class PinRefusedException(string message) : Exception(message);

public enum ReadEnd { Closed, TooBig }

/// <summary>
/// One connection to a Mac: TCP (no Nagle, keepalive), then TLS 1.3 with this PC's certificate and
/// the Mac's key checked against a pin, offering exactly one ALPN (`sill/1` for a session,
/// `sill-pair/1` for pairing) and the SNI "sill". Inside: Sill's 14-byte framed messages.
/// Writes are serialized; reads run on one loop.
/// </summary>
public sealed class SillConnection : IAsyncDisposable
{
    public const string SessionAlpn = "sill/1";
    public const string PairingAlpn = "sill-pair/1";
    public const string ServerName = "sill";
    public static readonly TimeSpan DialTimeout = TimeSpan.FromSeconds(10);

    /// <summary>TEST ONLY: the TLS version. Sill hosts speak 1.3 alone; .NET on macOS cannot.</summary>
    internal static SslProtocols Protocols = SslProtocols.Tls13;

    readonly TcpClient tcp;
    readonly Stream stream;
    readonly SemaphoreSlim writeLock = new(1, 1);
    readonly CancellationTokenSource life = new();

    /// <summary>The Mac's key as this connection's handshake showed it; null on a plain connection.</summary>
    public byte[]? PeerFingerprint { get; }
    public string? NegotiatedAlpn { get; }
    public string RemoteDescription { get; }

    SillConnection(TcpClient tcp, Stream stream, byte[]? peer, string? alpn, string remote)
    {
        this.tcp = tcp; this.stream = stream; PeerFingerprint = peer; NegotiatedAlpn = alpn; RemoteDescription = remote;
    }

    public static async Task<SillConnection> ConnectAsync(string host, int port, Trust trust, string alpn, DeviceIdentity? identity,
                                                          CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DialTimeout);
        var tcp = new TcpClient(System.Net.Sockets.AddressFamily.InterNetworkV6) { NoDelay = true };
        tcp.Client.DualMode = true;
        try
        {
            try { await tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false); }
            catch (SocketException) when (System.Net.IPAddress.TryParse(host, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                // Some stacks refuse a dual-mode socket for an IPv4 literal: fall back to IPv4.
                tcp.Dispose();
                tcp = new TcpClient(System.Net.Sockets.AddressFamily.InterNetwork) { NoDelay = true };
                await tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            }
            ConfigureKeepAlive(tcp.Client);
            var remote = $"{host}:{port}";
            if (trust is Trust.Plain)
                return new SillConnection(tcp, tcp.GetStream(), null, null, remote);

            if (identity is null) throw new InvalidOperationException("A TLS dial needs this PC's identity.");
            byte[]? seen = null;
            bool pinRefused = false;
            var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = ServerName,
                EnabledSslProtocols = Protocols,
                ApplicationProtocols = [new SslApplicationProtocol(alpn)],
                ClientCertificates = new X509CertificateCollection { identity.Certificate },
                LocalCertificateSelectionCallback = (_, _, _, _, _) => identity.Certificate,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                // The pin is the whole of trust: names, dates and chains are never evaluated.
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    using var c2 = cert as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
                    seen = Spki.Fingerprint(c2);
                    if (seen is null) return false;
                    if (trust is Trust.Pinned p && !p.Fingerprint.AsSpan().SequenceEqual(seen)) { pinRefused = true; return false; }
                    return true;
                },
                AllowRenegotiation = false,
            };
            try
            {
                await ssl.AuthenticateAsClientAsync(options, timeout.Token).ConfigureAwait(false);
            }
            catch (AuthenticationException) when (pinRefused)
            {
                await ssl.DisposeAsync().ConfigureAwait(false);
                throw new PinRefusedException($"{host} answered with another key than the one saved for this Mac.");
            }
            return new SillConnection(tcp, ssl, seen, ssl.NegotiatedApplicationProtocol.ToString(), remote);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    static void ConfigureKeepAlive(Socket s)
    {
        try
        {
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 5);
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 2);
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch (SocketException) { }
        catch (PlatformNotSupportedException) { }
    }

    public async Task SendAsync(StreamMessageKind kind, ReadOnlyMemory<byte> payload, bool isKeyframe = false)
    {
        var bytes = StreamMessage.Serialize(kind, payload.Span, isKeyframe: isKeyframe);
        await writeLock.WaitAsync(life.Token).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(bytes, life.Token).ConfigureAwait(false);
            await stream.FlushAsync(life.Token).ConfigureAwait(false);
        }
        finally { writeLock.Release(); }
    }

    public Task SendJsonAsync<T>(StreamMessageKind kind, T value) => SendAsync(kind, WireJson.Encode(value));

    /// <summary>
    /// Reads messages until the connection ends. A header announcing more than the kind's cap ends
    /// the read: nothing a Sill host sends is bigger. <paramref name="onBytes"/> stamps liveness.
    /// </summary>
    public async Task<ReadEnd> ReadLoopAsync(Func<StreamHeader, byte[], ValueTask> onMessage, Action? onBytes = null, CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, life.Token);
        var header = new byte[StreamMessage.HeaderLength];
        try
        {
            while (true)
            {
                if (!await ReadExactlyAsync(header, linked.Token, onBytes).ConfigureAwait(false)) return ReadEnd.Closed;
                var h = StreamMessage.ParseHeader(header)!.Value;
                if (h.PayloadLength > StreamMessage.CapFor(h.Kind)) return ReadEnd.TooBig;
                var payload = h.PayloadLength == 0 ? [] : new byte[h.PayloadLength];
                if (h.PayloadLength > 0 && !await ReadExactlyAsync(payload, linked.Token, onBytes).ConfigureAwait(false)) return ReadEnd.Closed;
                if (h.Kind == StreamMessageKind.Unknown) continue;   // a kind this build does not know
                await onMessage(h, payload).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { return ReadEnd.Closed; }
        catch (IOException) { return ReadEnd.Closed; }
        catch (ObjectDisposedException) { return ReadEnd.Closed; }
    }

    /// <summary>Reads exactly one message (the pairing exchange's kind 20), within <paramref name="timeout"/>.</summary>
    public async Task<(StreamHeader Header, byte[] Payload)?> ReadOneAsync(int cap, TimeSpan timeout)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        cts.CancelAfter(timeout);
        var header = new byte[StreamMessage.HeaderLength];
        try
        {
            if (!await ReadExactlyAsync(header, cts.Token, null).ConfigureAwait(false)) return null;
            var h = StreamMessage.ParseHeader(header)!.Value;
            if (h.PayloadLength <= 0 || h.PayloadLength > cap) return null;
            var payload = new byte[h.PayloadLength];
            if (!await ReadExactlyAsync(payload, cts.Token, null).ConfigureAwait(false)) return null;
            return (h, payload);
        }
        catch (OperationCanceledException) { return null; }
        catch (IOException) { return null; }
    }

    async Task<bool> ReadExactlyAsync(byte[] buffer, CancellationToken ct, Action? onBytes)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
            onBytes?.Invoke();
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (life.IsCancellationRequested) return;
        life.Cancel();
        try { await stream.DisposeAsync().ConfigureAwait(false); } catch (IOException) { }
        tcp.Dispose();
    }
}
