using WindowSill.Core.Identity;
using WindowSill.Core.Pairing;
using WindowSill.Core.Text;
using WindowSill.Core.Wire;

namespace WindowSill.Core.Net;

/// <summary>One endpoint to dial: a Bonjour row's resolved host and port, or a typed or linked address.</summary>
public sealed record Endpoint(string Host, int Port, string Label);

/// <summary>What one pairing exchange ended with.</summary>
public abstract record PairOutcome
{
    /// <summary>Kind 20, with the key the proof was made with (null for an ask) and the Mac's key as the handshake showed it.</summary>
    public sealed record Answer(PairResult Result, byte[]? ProofKey, byte[] MacFingerprint, Endpoint Endpoint) : PairOutcome;
    /// <summary>No endpoint answered: the connection failed, closed, or no kind 20 came within 15 s.</summary>
    public sealed record NoAnswer(string Why, bool PinRefused) : PairOutcome;
}

/// <summary>
/// Pairing (docs/remote-access-plan.md §3.5–3.6 and docs/home-pairing-plan.md §7): a TLS connection
/// with ALPN `sill-pair/1`, exactly one kind 19 from this PC and one kind 20 back, then close.
/// Proofs bind the fingerprints the handshake showed, never ones from a message.
/// </summary>
public sealed class PairingClient(DeviceIdentity identity, string deviceName, string model)
{
    public static readonly TimeSpan ReplyDeadline = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Dials <paramref name="targets"/> in turn until one answers, then sends kind 19 with
    /// <paramref name="method"/>. <paramref name="makeKey"/> turns the Mac's fingerprint into the
    /// proof key (PBKDF2 for a code, the link's secret for a QR); null for "ask" and "cancel".
    /// </summary>
    public async Task<PairOutcome> ExchangeAsync(IReadOnlyList<Endpoint> targets, byte[]? pin, string method,
                                                 Func<byte[], byte[]?>? makeKey, CancellationToken ct = default)
    {
        var why = "no address to dial";
        bool pinRefused = false;
        foreach (var target in targets)
        {
            SillConnection c;
            try
            {
                c = await SillConnection.ConnectAsync(target.Host, target.Port, pin is null ? new Trust.AnyKey() : new Trust.Pinned(pin),
                                                      SillConnection.PairingAlpn, identity, ct).ConfigureAwait(false);
            }
            catch (PinRefusedException e) { why = e.Message; pinRefused = true; continue; }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                why = $"{target.Label}: {e.Message}";
                continue;
            }
            await using (c)
            {
                var fpMac = c.PeerFingerprint!;
                byte[]? key = null;
                string proof = "";
                if (makeKey is not null)
                {
                    // The typed path's PBKDF2 takes a moment: off the caller's thread.
                    key = await Task.Run(() => makeKey(fpMac), ct).ConfigureAwait(false);
                    if (key is null) return new PairOutcome.NoAnswer("could not make the pairing key", false);
                    proof = Base64Url.Encode(PairingProof.DeviceProof(key, identity.Fingerprint, fpMac));
                }
                var request = new PairRequest { Method = method, Proof = proof, Name = SafeText.Label(deviceName), Model = model };
                try
                {
                    await c.SendJsonAsync(StreamMessageKind.PairRequest, request).ConfigureAwait(false);
                }
                catch (Exception e) { why = e.Message; continue; }
                var reply = await c.ReadOneAsync(StreamMessage.MaxPairingPayload, ReplyDeadline).ConfigureAwait(false);
                if (reply is not { } r || r.Header.Kind != StreamMessageKind.PairResult || WireJson.Decode<PairResult>(r.Payload) is not { } result)
                    return new PairOutcome.NoAnswer($"{target.Label} did not answer the pairing request", false);
                return new PairOutcome.Answer(result, key, fpMac, target);
            }
        }
        return new PairOutcome.NoAnswer(why, pinRefused);
    }

    /// <summary>
    /// Kind 20 ok, checked: proof_M for the keys of this very connection, the Mac ID of that key, and
    /// a 32-byte recognition key. Nothing is saved unless this holds.
    /// </summary>
    public bool Verify(PairOutcome.Answer a)
    {
        var r = a.Result;
        return r.Ok && a.ProofKey is not null && r.Proof is not null && Base64Url.Decode(r.Proof) is { } proofM
            && PairingProof.IsValidMacProof(proofM, a.ProofKey, a.MacFingerprint, identity.Fingerprint)
            && r.MacId == MacId.Make(a.MacFingerprint)
            && r.RecognitionKey is not null && Base64Url.Decode(r.RecognitionKey) is { Length: 32 };
    }

    /// <summary>The words for a refused pairing (DiscoveryPolicy.homeRefusal and the remote path's).</summary>
    public static string Problem(PairResult r, string mac)
    {
        if (r.UnknownReasonMessage is { } words) return words;
        return r.Reason switch
        {
            PairResult.ReasonCode => r.TriesLeft is int left
                ? $"That code didn’t match. {left} {(left == 1 ? "try" : "tries")} left."
                : "That code didn’t match.",
            PairResult.Expired => $"The code on {mac} expired. Click {mac} again for a new one.",
            PairResult.Stopped => $"{mac} stopped pairing after too many wrong codes. Open Pair iPhone or iPad… in Sill on the Mac to start again.",
            PairResult.Closed => $"{mac} isn’t showing a pairing code. In Sill on the Mac, choose Pair iPhone or iPad…",
            PairResult.Busy => $"{mac} is busy. Try again in a moment.",
            PairResult.OpenOnMac => $"On {mac}, choose Pair iPhone or iPad… in the Sill menu, then try again.",
            PairResult.LockedReason => $"{mac} is locked. Unlock it, then try again.",
            _ => $"{mac} refused the pairing.",
        };
    }
}
