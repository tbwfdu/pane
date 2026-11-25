using WindowSill.Core.Identity;
using WindowSill.Core.Net;
using WindowSill.Core.Pairing;
using WindowSill.Core.Text;
using WindowSill.Core.Wire;

namespace WindowSill.Core.Session;

/// <summary>Where pairing stands, for the connect screen's pairing panel.</summary>
public abstract record PairingState
{
    public sealed record Idle : PairingState;
    public sealed record Working(string Text) : PairingState;
    /// <summary>The Mac shows a code for this PC (an ask answered "shown"): type it.</summary>
    public sealed record CodeShown(string MacName) : PairingState;
    public sealed record Failed(string Text) : PairingState;
    public sealed record Paired(string MacName) : PairingState;
}

/// <summary>
/// Everything between a click and a session (StreamClient's connect half: dial, homeDial, the ask,
/// pairing at home and from afar, saved Macs, the reconnect). One session at a time per window.
/// Events are raised off the UI thread.
/// </summary>
public sealed class Connector
{
    public event Action<string>? StatusChanged;
    public event Action<PairingState>? PairingChanged;
    public event Action<StreamSession>? SessionStarted;
    public event Action<StreamSession, SessionEnd, GoodbyePolicy.Outcome>? SessionEnded;
    public event Action? SavedMacsChanged;

    readonly DeviceIdentity identity;
    readonly SavedMacStore store;
    readonly PairingClient pairing;
    readonly object gate = new();
    List<SavedMac> saved;
    StreamSession? session;
    CancellationTokenSource? reconnect;

    /// <summary>The ask under way: the row and the key it saw, kept for the code typed next.</summary>
    (DiscoveredMac Row, byte[] Key, SavedMac? Replaces)? ask;

    /// <summary>The rows Bonjour lists now, kept current by the app's browser.</summary>
    public Func<IReadOnlyList<DiscoveredMac>> Rows { get; set; } = () => [];
    /// <summary>This PC's switch for development hosts (a SillHost with a plain door).</summary>
    public bool AllowPlainHosts { get; set; }

    public Connector(DeviceIdentity identity, SavedMacStore store, string deviceName, string model)
    {
        this.identity = identity;
        this.store = store;
        pairing = new PairingClient(identity, deviceName, model);
        saved = store.Load();
    }

    public IReadOnlyList<SavedMac> SavedMacs { get { lock (gate) return saved.ToList(); } }
    public StreamSession? Session => session;

    // MARK: Clicks

    /// <summary>A click on a Bonjour row: dialed by its door and what this PC knows of its Mac.</summary>
    public async Task ClickRowAsync(DiscoveredMac row)
    {
        CancelReconnect();
        var mac = DiscoveryPolicy.SavedFor(row, SavedMacs);
        Diagnostics.Log($"click: {row.ServiceName} at {row.Host}:{row.Port}, door {row.Door}, {(mac is null ? "not saved" : $"saved as {mac.MacId}")}, dial {DiscoveryPolicy.ForClick(row.Door, mac, AllowPlainHosts)}");
        var name = mac?.Name ?? row.ServiceName;
        switch (DiscoveryPolicy.ForClick(row.Door, mac, AllowPlainHosts))
        {
            case HomeDial.UpdateSill:
                Status(DiscoveryPolicy.UpdateSillStatus(name));
                return;
            case HomeDial.Plain:
                await StartSessionAsync(row.Endpoint, new Trust.Plain(), name, null, row.ServiceName).ConfigureAwait(false);
                return;
            case HomeDial.AnyKey:
                await StartSessionAsync(row.Endpoint, new Trust.AnyKey(), name, null, row.ServiceName).ConfigureAwait(false);
                return;
            case HomeDial.Pinned:
                await StartSessionAsync(row.Endpoint, new Trust.Pinned(mac!.FingerprintBytes!), name, mac.MacId, row.ServiceName).ConfigureAwait(false);
                return;
            case HomeDial.AskPinned:
            case HomeDial.AskAnyKey:
                // A saved Mac that removed this PC is asked pinned to its key (only its trust in this
                // PC changed, so no look-alike can answer); an unsaved one with any key.
                await AskAsync(row, mac, pinned: mac?.FingerprintBytes).ConfigureAwait(false);
                return;
        }
    }

    /// <summary>
    /// A click on a saved Mac: its Bonjour row when one is listed (pinned), else its own addresses
    /// through the remote door, each pinned to its key, in order.
    /// </summary>
    public async Task ConnectSavedAsync(SavedMac mac)
    {
        CancelReconnect();
        var row = Rows().FirstOrDefault(r => DiscoveryPolicy.SavedFor(r, [mac]) is not null && r.Door != HomeDoorTxt.Door.Plain);
        if (row is not null) { await ClickRowAsync(row).ConfigureAwait(false); return; }
        if (mac.Revoked)
        {
            Status($"{mac.Name} removed this PC. Pair it again from the Mac’s row, or with a code.");
            return;
        }
        var endpoints = mac.RemoteEndpoints().ToList();
        if (endpoints.Count == 0)
        {
            Status($"{mac.Name} isn’t on this network, and it hasn’t shared an address to reach it from afar. Turn on Remote Access in Sill on the Mac.");
            return;
        }
        foreach (var e in endpoints)
        {
            Status($"Connecting to {mac.Name} through {e.Label}…");
            if (await StartSessionAsync(e, new Trust.Pinned(mac.FingerprintBytes!), mac.Name, mac.MacId, null, quiet: true).ConfigureAwait(false))
                return;
        }
        Status($"Couldn’t reach {mac.Name}. Check that the Mac is awake and Sill is running.");
    }

    // MARK: Pairing at home: the ask

    async Task AskAsync(DiscoveredMac row, SavedMac? replaces, byte[]? pinned)
    {
        var name = replaces?.Name ?? row.ServiceName;
        Pairing(new PairingState.Working($"Asking {name} to pair…"));
        var outcome = await pairing.ExchangeAsync([row.Endpoint], pinned, PairRequest.Ask, null).ConfigureAwait(false);
        Diagnostics.Log($"ask: {(outcome is PairOutcome.Answer ans ? $"answered ok={ans.Result.Ok} reason={ans.Result.Reason}" : $"no answer: {((PairOutcome.NoAnswer)outcome).Why}")}");
        if (outcome is not PairOutcome.Answer a)
        {
            var why = ((PairOutcome.NoAnswer)outcome).PinRefused
                ? $"Another key answered as {name}. If the Mac was set up again, forget it here and pair again."
                : $"{name} didn’t answer. Check that Sill is running on the Mac.";
            Pairing(new PairingState.Failed(why));
            return;
        }
        var r = a.Result;
        if (r.Ok)
        {
            // An ok without a proof is the USB cable's (this PC never claims the cable): refused.
            Pairing(new PairingState.Failed($"{name} answered in a way Window Sill doesn’t take. Pair with the code instead."));
            return;
        }
        if (r.Reason == PairResult.Shown)
        {
            ask = (row, a.MacFingerprint, replaces);
            Pairing(new PairingState.CodeShown(name));
            Status($"{name} shows a 12-digit code. Type it here.");
            return;
        }
        Pairing(new PairingState.Failed(PairingClient.Problem(r, name)));
    }

    /// <summary>The code the Mac shows after an ask, typed: a proof to the same Mac, pinned to the key the ask saw.</summary>
    public async Task SubmitAskCodeAsync(string text)
    {
        if (ask is not { } pending) return;
        var (code, problem) = PairingCode.Check(text);
        if (problem != PairingCode.Problem.None)
        {
            Pairing(new PairingState.Failed(problem == PairingCode.Problem.Length ? "A code has 12 digits." : "That code has a typo. Check it against your Mac."));
            Pairing(new PairingState.CodeShown(pending.Replaces?.Name ?? pending.Row.ServiceName));
            return;
        }
        var name = pending.Replaces?.Name ?? pending.Row.ServiceName;
        Pairing(new PairingState.Working($"Pairing with {name}…"));
        var outcome = await pairing.ExchangeAsync([pending.Row.Endpoint], pending.Key, PairRequest.Code,
            fp => PairingProof.CodeKey(code!, fp)).ConfigureAwait(false);
        if (await FinishPairingAsync(outcome, PairRequest.Code, name, pending.Row.ServiceName, null, null).ConfigureAwait(false) is { } mac)
        {
            ask = null;
            await StartSessionAsync(pending.Row.Endpoint, new Trust.Pinned(mac.FingerprintBytes!), mac.Name, mac.MacId, pending.Row.ServiceName)
                .ConfigureAwait(false);
        }
        else if (outcome is PairOutcome.Answer { Result.Reason: PairResult.ReasonCode })
        {
            Pairing(new PairingState.CodeShown(name));   // a wrong code: the window still takes others
        }
    }

    /// <summary>Cancel on the code panel: "I no longer need the code you showed for me".</summary>
    public async Task CancelAskAsync()
    {
        if (ask is not { } pending) { Pairing(new PairingState.Idle()); return; }
        ask = null;
        Pairing(new PairingState.Idle());
        _ = await pairing.ExchangeAsync([pending.Row.Endpoint], pending.Key, PairRequest.Cancel, null).ConfigureAwait(false);
    }

    // MARK: Pairing from afar: a typed address and code, or a link

    /// <summary>Add a Mac: its address (Remote Access's) and the code Sill on the Mac shows.</summary>
    public async Task PairTypedAsync(string addressText, string codeText)
    {
        var (address, failure) = AddressParser.Parse(addressText);
        if (failure == AddressParser.Failure.PairingLink) { await PairLinkAsync(addressText).ConfigureAwait(false); return; }
        if (address is null) { Pairing(new PairingState.Failed(AddressProblem(failure))); return; }
        var (code, problem) = PairingCode.Check(codeText);
        if (problem != PairingCode.Problem.None)
        {
            Pairing(new PairingState.Failed(problem == PairingCode.Problem.Length ? "A code has 12 digits." : "That code has a typo. Check it against your Mac."));
            return;
        }
        var endpoint = new Endpoint(address.Host, address.Port ?? SavedMac.DefaultRemotePort, address.Text);
        Pairing(new PairingState.Working($"Pairing with {address.Text}…"));
        var outcome = await pairing.ExchangeAsync([endpoint], null, PairRequest.Code, fp => PairingProof.CodeKey(code!, fp)).ConfigureAwait(false);
        if (await FinishPairingAsync(outcome, PairRequest.Code, address.Text, null, null, address).ConfigureAwait(false) is { } mac)
            await StartSessionAsync(endpoint, new Trust.Pinned(mac.FingerprintBytes!), mac.Name, mac.MacId, null).ConfigureAwait(false);
    }

    /// <summary>A sill://pair link (pasted or opened): the Mac's key is the link's, so nothing else can answer.</summary>
    public async Task PairLinkAsync(string text)
    {
        var (link, failure, detail) = PairLink.Parse(text);
        if (link is null)
        {
            Pairing(new PairingState.Failed(failure switch
            {
                PairLink.Failure.Version => "This pairing link is from a newer Sill. Update Window Sill.",
                PairLink.Failure.Address => $"This pairing link has an address Window Sill can’t use ({detail}).",
                _ => "That isn’t a working Sill pairing link.",
            }));
            return;
        }
        // Bonjour rows first (the Mac at home, any door with TLS), then the link's own addresses.
        var targets = Rows().Where(r => r.Door != HomeDoorTxt.Door.Plain).Select(r => r.Endpoint)
            .Concat(link.Addresses.Select(a => new Endpoint(a.Host, a.Port ?? link.Port, a.Text))).ToList();
        Pairing(new PairingState.Working($"Pairing with {link.Name}…"));
        var outcome = await pairing.ExchangeAsync(targets, link.Fingerprint, PairRequest.Qr, _ => link.Secret).ConfigureAwait(false);
        var bonjour = outcome is PairOutcome.Answer ans ? Rows().FirstOrDefault(r => r.Endpoint == ans.Endpoint)?.ServiceName : null;
        if (await FinishPairingAsync(outcome, PairRequest.Qr, link.Name, bonjour, link, null).ConfigureAwait(false) is { } mac
            && outcome is PairOutcome.Answer won)
            await StartSessionAsync(won.Endpoint, new Trust.Pinned(mac.FingerprintBytes!), mac.Name, mac.MacId, bonjour).ConfigureAwait(false);
    }

    async Task<SavedMac?> FinishPairingAsync(PairOutcome outcome, string method, string name, string? bonjourName, PairLink? link, ParsedAddress? typed)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        if (outcome is PairOutcome.NoAnswer none)
        {
            Pairing(new PairingState.Failed(none.PinRefused ? $"Another key answered for {name}: not the Mac in the link." : $"Couldn’t reach {name}: {none.Why}"));
            return null;
        }
        var a = (PairOutcome.Answer)outcome;
        if (!a.Result.Ok)
        {
            if (a.Result.Reason == PairResult.Busy && a.Result.RetryAfter is double wait)
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 0.2, 10))).ConfigureAwait(false);
            Pairing(new PairingState.Failed(PairingClient.Problem(a.Result, name)));
            return null;
        }
        if (!pairing.Verify(a))
        {
            Pairing(new PairingState.Failed($"{name} couldn’t prove it’s the Mac showing the code. Nothing was saved."));
            return null;
        }
        var mac = SavedMacStore.FromPairing(a.Result, a.MacFingerprint, method, name, bonjourName, link, typed);
        lock (gate)
        {
            // A new pairing replaces any record of the same Mac, and any revoked record under its name.
            saved.RemoveAll(m => m.MacId == mac.MacId || (m.Revoked && bonjourName is not null && m.BonjourName == bonjourName));
            saved.Add(mac);
            store.Save(saved);
        }
        SavedMacsChanged?.Invoke();
        Pairing(new PairingState.Paired(mac.Name));
        return mac;
    }

    public void Forget(string macId)
    {
        lock (gate)
        {
            saved.RemoveAll(m => m.MacId == macId);
            store.Save(saved);
        }
        SavedMacsChanged?.Invoke();
    }

    // MARK: Sessions

    async Task<bool> StartSessionAsync(Endpoint endpoint, Trust trust, string name, string? macId, string? bonjourName, bool quiet = false)
    {
        await DisconnectAsync(cancelReconnect: false).ConfigureAwait(false);
        if (!quiet) Status($"Connecting to {name}…");
        var s = new StreamSession(endpoint, trust, name, macId, identity);
        s.MacInfoReceived += info => OnMacInfo(s, info);
        s.Connected += () =>
        {
            Status($"Connected to {s.Name}.");
            Pairing(new PairingState.Idle());
            if (macId is not null) Touch(macId, bonjourName);
        };
        s.Ended += end => OnEnded(s, end, endpoint, trust, bonjourName);
        session = s;
        try
        {
            await s.StartAsync().ConfigureAwait(false);
        }
        catch (PinRefusedException e)
        {
            Diagnostics.Log($"session: {e.Message}");
            session = null;
            Status($"Another key answered as {name}. If the Mac was set up again, forget it and pair again.");
            return false;
        }
        catch (Exception e)
        {
            Diagnostics.Log($"session: dial failed: {e.GetType().Name}: {e.Message}");
            session = null;
            if (!quiet) Status($"Couldn’t connect to {name}: {e.Message}");
            return false;
        }
        // Whoever shows the session subscribes, then starts its reading (StreamSession.StartReading);
        // with nobody listening, the connector starts it itself.
        if (SessionStarted is null) s.StartReading();
        else SessionStarted.Invoke(s);
        // Over TLS the Mac may still refuse this PC's key in the handshake's last step: no first
        // window list within 10 s ends the dial with words.
        _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(async _ =>
        {
            if (session == s && !s.IsConnected) { Status($"{name} didn’t let this PC in. If it asks devices to pair, click it to pair."); await s.DisposeAsync(); }
        });
        return true;
    }

    void OnMacInfo(StreamSession s, VerifiedMacInfo v)
    {
        if (s.MacId is not { } id) return;
        bool changed;
        lock (gate)
        {
            var mac = saved.FirstOrDefault(m => m.MacId == id);
            changed = mac is not null && SavedMacStore.Refresh(mac, v.Info, v.Fingerprint);
            if (changed) store.Save(saved);
        }
        if (changed) SavedMacsChanged?.Invoke();
    }

    void Touch(string macId, string? bonjourName)
    {
        lock (gate)
        {
            if (saved.FirstOrDefault(m => m.MacId == macId) is not { } mac) return;
            mac.LastConnectedAt = DateTimeOffset.UtcNow;
            if (bonjourName is not null) mac.BonjourName = bonjourName;
            store.Save(saved);
        }
    }

    void OnEnded(StreamSession s, SessionEnd end, Endpoint endpoint, Trust trust, string? bonjourName)
    {
        // A session another one replaced (a click, the reconnect's next dial) ends quietly.
        if (replacing == s || (session is not null && session != s))
        {
            if (replacing == s) replacing = null;
            SessionEnded?.Invoke(s, end, GoodbyePolicy.For(end.Goodbye, s.Name, s.MacId is not null));
            return;
        }
        session = null;
        if (userEnded)
        {
            userEnded = false;
            Status($"Disconnected from {s.Name}.");
            SessionEnded?.Invoke(s, end, new GoodbyePolicy.Outcome($"Disconnected from {s.Name}.", false, false));
            return;
        }
        if (!end.WasConnected && end.Goodbye is null && trust is not Trust.Plain && reconnect is null)
            Status($"{s.Name} closed the connection before letting this PC in. If it asks devices to pair, click it to pair.");
        var isSaved = s.MacId is not null;
        var outcome = GoodbyePolicy.For(end.Goodbye, s.Name, isSaved);
        if (end.Goodbye?.Reason == Goodbye.Removed && s.MacId is { } id)
        {
            lock (gate)
            {
                if (saved.FirstOrDefault(m => m.MacId == id) is { } mac) { mac.Revoked = true; store.Save(saved); }
            }
            SavedMacsChanged?.Invoke();
        }
        if (end.WasConnected || end.Goodbye is not null) Status(outcome.Text);
        SessionEnded?.Invoke(s, end, outcome);
        if (outcome.Reconnect && end.WasConnected) StartReconnect(s, endpoint, trust, bonjourName);
    }

    bool userEnded;
    StreamSession? replacing;

    /// <summary>
    /// The automatic reconnect: a saved Mac by its row or addresses; an unsaved one only at the same
    /// endpoint and pinned to the key its lost session saw, never with any key (the security scan's
    /// finding 3: anyone can advertise any name).
    /// </summary>
    void StartReconnect(StreamSession lost, Endpoint endpoint, Trust trust, string? bonjourName)
    {
        CancelReconnect();
        var cts = new CancellationTokenSource();
        reconnect = cts;
        var seen = lost.PeerFingerprint;
        _ = Task.Run(async () =>
        {
            var started = DateTimeOffset.UtcNow;
            for (int attempt = 0; !cts.IsCancellationRequested; attempt++)
            {
                if (DateTimeOffset.UtcNow - started > ReconnectPolicy.GiveUpAfter) { Status($"{lost.Name} is still away. Click it to try again."); return; }
                try { await Task.Delay(ReconnectPolicy.Delay(attempt), cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                if (lost.MacId is { } id && SavedMacs.FirstOrDefault(m => m.MacId == id) is { Revoked: false } mac)
                {
                    var row = Rows().FirstOrDefault(r => DiscoveryPolicy.SavedFor(r, [mac]) is not null && r.Door != HomeDoorTxt.Door.Plain);
                    var targets = row is not null ? [row.Endpoint] : mac.RemoteEndpoints().Prepend(endpoint).Distinct().ToList();
                    foreach (var t in targets)
                        if (!cts.IsCancellationRequested && await StartSessionAsync(t, new Trust.Pinned(mac.FingerprintBytes!), mac.Name, mac.MacId, row?.ServiceName, quiet: true).ConfigureAwait(false))
                        { reconnect = null; return; }
                }
                else
                {
                    var t2 = trust is Trust.AnyKey && seen is not null ? new Trust.Pinned(seen) : trust;
                    var row = bonjourName is null ? null : Rows().FirstOrDefault(r => r.ServiceName == bonjourName);
                    if (await StartSessionAsync(row?.Endpoint ?? endpoint, t2, lost.Name, null, bonjourName, quiet: true).ConfigureAwait(false))
                    { reconnect = null; return; }
                }
            }
        });
    }

    void CancelReconnect()
    {
        reconnect?.Cancel();
        reconnect = null;
    }

    public async Task DisconnectAsync(bool cancelReconnect = true)
    {
        if (cancelReconnect) CancelReconnect();
        if (session is { } s)
        {
            userEnded = cancelReconnect;
            if (!cancelReconnect) replacing = s;
            session = null;
            await s.DisposeAsync().ConfigureAwait(false);
        }
    }

    void Status(string text) => StatusChanged?.Invoke(text);
    void Pairing(PairingState state) => PairingChanged?.Invoke(state);

    static string AddressProblem(AddressParser.Failure f) => f switch
    {
        AddressParser.Failure.Empty => "Type the Mac’s address, as Sill’s Remote Access settings show it.",
        AddressParser.Failure.Zone => "That address only works on the network it was copied from. Use another.",
        AddressParser.Failure.IPv4 => "That isn’t a complete IPv4 address (four numbers from 0 to 255).",
        AddressParser.Failure.Port => "The port must be a number from 1 to 65535.",
        _ => "That isn’t an address Window Sill can dial.",
    };
}
