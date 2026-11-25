using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using WindowSill.Core.Identity;
using WindowSill.Core.Net;
using WindowSill.Core.Pairing;
using WindowSill.Core.Wire;

namespace WindowSill.Core.Session;

/// <summary>Why a session ended, for the connect screen (GoodbyePolicy) and the reconnect.</summary>
public sealed record SessionEnd(Goodbye? Goodbye, string? Error, bool PinRefused, bool WasConnected);

/// <summary>A verified kind 18: the Mac's signed MacInfo and the fingerprint of the key that signed it.</summary>
public sealed record VerifiedMacInfo(MacInfo Info, byte[] Fingerprint);

/// <summary>
/// One session with a Mac (StreamClient.swift's session half, without the iOS path-following): the
/// hello first, the catalog, frames and settings in, input and choices out. Events are raised on the
/// read loop's thread; the UI marshals them onto its dispatcher. Thread-safe sends, in order.
/// </summary>
public sealed class StreamSession : IAsyncDisposable
{
    // MARK: Events (raised off the UI thread)

    public event Action? Connected;
    public event Action<WindowList>? WindowListReceived;
    public event Action<HostSettingsState>? SettingsReceived;
    public event Action<ParameterSets>? ParameterSetsReceived;
    /// <summary>One HEVC access unit (length-prefixed NALs), whether it is a keyframe, and the host's timestamp.</summary>
    public event Action<byte[], bool, double>? FrameReceived;
    public event Action<uint, byte[]>? ThumbnailReceived;
    public event Action<string, byte[]>? IconReceived;
    public event Action<List<AppInfo>>? AppsReceived;
    public event Action<CursorShape>? CursorShapeReceived;
    public event Action<MacPointer>? MacPointerReceived;
    public event Action<MacMenu>? TopMenuReceived;
    public event Action<string>? ClipboardTextReceived;
    public event Action<VerifiedMacInfo>? MacInfoReceived;
    public event Action<SessionEnd>? Ended;

    // MARK: State

    public string Name { get; private set; }
    public string? MacId { get; }
    public Trust Trust { get; }
    public Endpoint Endpoint { get; }
    public byte[]? PeerFingerprint => connection?.PeerFingerprint;
    public bool IsConnected { get; private set; }
    public WindowList? LastList { get; private set; }
    public HostSettingsState? LastSettings { get; private set; }

    /// <summary>This PC's Share Clipboard switch: subscribes to the Mac's copies while on.</summary>
    public bool ShareClipboard { get => shareClipboard; set { shareClipboard = value; _ = UpdateClipboardSubscriptionAsync(); } }

    public static string AppVersion { get; set; } = "0.1.0";
    public static string Build { get; set; } = "1";
    public static string DeviceName { get; set; } = Environment.MachineName;
    /// <summary>"Windows PC (…)": what the Mac's log and status call this device.</summary>
    public static string DeviceModel { get; set; } = "Windows PC";

    /// <summary>How long without a byte from the Mac before the session counts as gone (the host ticks while live).</summary>
    public static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(8);

    readonly DeviceIdentity? identity;
    SillConnection? connection;
    readonly CancellationTokenSource life = new();
    readonly ConcurrentQueue<(StreamMessageKind Kind, byte[] Payload, bool IsMove)> outgoing = new();
    readonly SemaphoreSlim outgoingSignal = new(0);
    long lastReceivedTicks = Stopwatch.GetTimestamp();
    Goodbye? goodbye;
    int ended;
    bool shareClipboard;
    bool clipboardSubscribed;
    int settingsToken = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 1_000_000) * 1000;
    int menuToken = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 1_000_000) * 1000;
    readonly ConcurrentDictionary<int, TaskCompletionSource<MacMenu>> menuWaits = new();
    readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> receiptWaits = new();
    double lastAutoDesktop = double.NegativeInfinity;
    StreamSource previousActive = StreamSource.NoneSource;

    // Measurement for ClientStats (once a second).
    readonly object statsGate = new();
    readonly List<double> frameAges = [], rtts = [];
    int frames;
    /// <summary>The latest frame-rate, frame-age and round-trip medians, for the UI.</summary>
    public (int Fps, int FrameAgeMs, int RttMs) LatestStats { get; private set; } = (0, -1, -1);

    public StreamSession(Endpoint endpoint, Trust trust, string name, string? macId, DeviceIdentity? identity)
    {
        Endpoint = endpoint; Trust = trust; Name = name; MacId = macId; this.identity = identity;
    }

    /// <summary>Dials, sends the hello first, and starts reading. Throws if the dial fails.</summary>
    /// <summary>
    /// Dials and sends the hello. Reading starts only with <see cref="StartReading"/>, once whoever
    /// shows the session has subscribed to its events: the Mac sends its window list, settings and
    /// parameter sets within milliseconds of the hello, and sends none of them again until something
    /// changes, so an event raised before its subscriber exists is lost for good.
    /// </summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        Diagnostics.Log($"session: dialing {Endpoint.Label} at {Endpoint.Host}:{Endpoint.Port} ({TrustName})");
        connection = await SillConnection.ConnectAsync(Endpoint.Host, Endpoint.Port, Trust, SillConnection.SessionAlpn, identity, ct)
            .ConfigureAwait(false);
        Diagnostics.Log($"session: connected{(connection.PeerFingerprint is { } fp ? $", TLS {connection.NegotiatedAlpn}, Mac key {Pairing.MacId.ShortName(fp)}" : ", plain")}");
        // The hello is the first message on every session connection: a Mac with a device floor
        // judges the device by it before sending anything.
        await SendRawAsync(StreamMessageKind.Hello, WireJson.Encode(MakeHello())).ConfigureAwait(false);
        _ = Task.Run(WriteAsync);
    }

    int reading;

    /// <summary>Starts reading the Mac's messages (once). Call it after subscribing to the events.</summary>
    public void StartReading()
    {
        if (Interlocked.Exchange(ref reading, 1) == 1 || connection is null) return;
        Interlocked.Exchange(ref lastReceivedTicks, Stopwatch.GetTimestamp());
        // Over TLS the session is connected at its first window list (the Mac has admitted this key
        // by then); a plain door at once.
        if (Trust is Trust.Plain) MarkConnected();
        _ = Task.Run(ReadAsync);
        _ = Task.Run(TickAsync);
    }

    string TrustName => Trust switch { Trust.Plain => "plain", Trust.AnyKey => "TLS, any key", _ => "TLS, pinned" };

    static Hello MakeHello() => new()
    {
        AppVersion = AppVersion, Build = Build, Protocol = 1, Device = $"{DeviceModel} ({DeviceName})",
        // This client plays no sound yet (the Mac sends AAC-ELD), so it lists no codec and the Mac
        // sends no kind 43.
        Audio = null,
        OffConsoleView = Text.LockedMac.ViewGeneration,
    };

    void MarkConnected()
    {
        if (IsConnected) return;
        IsConnected = true;
        Connected?.Invoke();
        // Once per connection, now that the Mac has let this device in: the Mac's menus' top level.
        _ = SendJsonAsync(StreamMessageKind.FetchMenu, new FetchMenu { Token = NextMenuToken() });
    }

    async Task ReadAsync()
    {
        var c = connection!;
        string? error = null;
        try
        {
            var end = await c.ReadLoopAsync(HandleAsync, () => Interlocked.Exchange(ref lastReceivedTicks, Stopwatch.GetTimestamp()), life.Token)
                .ConfigureAwait(false);
            if (end == ReadEnd.TooBig) error = "The Mac sent a message larger than any Sill host sends.";
        }
        catch (Exception e) { error = e.Message; }
        await EndAsync(error).ConfigureAwait(false);
    }

    async Task TickAsync()
    {
        var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        long lastStats = Stopwatch.GetTimestamp();
        try
        {
            while (await timer.WaitForNextTickAsync(life.Token).ConfigureAwait(false))
            {
                if (Stopwatch.GetElapsedTime(Interlocked.Read(ref lastReceivedTicks)) > SilenceLimit)
                {
                    await EndAsync("The Mac stopped answering.").ConfigureAwait(false);
                    return;
                }
                // A ping carries this PC's monotonic clock; the pong echoes it for the round trip.
                var ping = new byte[8];
                BinaryPrimitives.WriteInt64BigEndian(ping, BitConverter.DoubleToInt64Bits(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency));
                _ = SendRawAsync(StreamMessageKind.Ping, ping);
                if (Stopwatch.GetElapsedTime(lastStats) >= TimeSpan.FromSeconds(1))
                {
                    lastStats = Stopwatch.GetTimestamp();
                    await SendStatsAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    async Task SendStatsAsync()
    {
        int fps, age, ageMax, rtt, rttMax;
        lock (statsGate)
        {
            fps = frames; frames = 0;
            (age, ageMax) = Summary(frameAges); frameAges.Clear();
            (rtt, rttMax) = Summary(rtts); rtts.Clear();
        }
        LatestStats = (fps, age, rtt < 0 ? LatestStats.RttMs : rtt);
        if (!IsConnected) return;
        await SendJsonAsync(StreamMessageKind.ClientStats, new ClientStats
        {
            Fps = fps, FrameAgeMs = age, RttMs = rtt, Device = $"{DeviceModel} ({DeviceName})", FrameAgeMaxMs = ageMax, RttMaxMs = rttMax,
        }).ConfigureAwait(false);
    }

    /// <summary>A second's median and maximum, -1 for a second without samples.</summary>
    static (int Median, int Max) Summary(List<double> samples)
    {
        if (samples.Count == 0) return (-1, -1);
        var sorted = samples.Order().ToList();
        return ((int)sorted[sorted.Count / 2], (int)sorted[^1]);
    }

    int logged;

    ValueTask HandleAsync(StreamHeader header, byte[] data)
    {
        // The first messages of a session, by kind and size: enough to see where a session stops.
        if (logged < 12 && header.Kind is not (StreamMessageKind.Pong or StreamMessageKind.Tick))
        {
            logged++;
            Diagnostics.Log($"session: received kind {(int)header.Kind} ({header.Kind}), {data.Length} bytes{(header.IsKeyframe ? ", keyframe" : "")}");
        }
        switch (header.Kind)
        {
            case StreamMessageKind.ParameterSets:
                if (ParameterSets.Decode(data) is { } ps) ParameterSetsReceived?.Invoke(ps);
                break;
            case StreamMessageKind.Frame:
                var age = (StreamMessage.Now() - header.Timestamp) * 1000;
                lock (statsGate)
                {
                    frames++;
                    if (double.IsFinite(age)) frameAges.Add(Math.Clamp(age, 0, 10_000));
                }
                FrameReceived?.Invoke(data, header.IsKeyframe, header.Timestamp);
                break;
            case StreamMessageKind.WindowList:
                if (WireJson.Decode<WindowList>(data) is { } list) OnList(list);
                break;
            case StreamMessageKind.Thumbnail:
                if (ImageBlob.DecodeThumbnail(data) is { } t) ThumbnailReceived?.Invoke(t.WindowId, t.Jpeg);
                break;
            case StreamMessageKind.AppIcon:
                if (ImageBlob.DecodeIcon(data) is { } i) IconReceived?.Invoke(i.BundleId, i.Png);
                break;
            case StreamMessageKind.AppList:
                if (WireJson.Decode<List<AppInfo>>(data) is { } apps) AppsReceived?.Invoke(apps);
                break;
            case StreamMessageKind.CursorShape:
                if (CursorShape.Decode(data) is { } shape) CursorShapeReceived?.Invoke(shape);
                break;
            case StreamMessageKind.MacPointer:
                if (WireJson.Decode<MacPointer>(data) is { } pointer) MacPointerReceived?.Invoke(pointer);
                break;
            case StreamMessageKind.HostSettings:
                if (WireJson.Decode<HostSettingsState>(data) is { } state) { LastSettings = state; SettingsReceived?.Invoke(state); }
                break;
            case StreamMessageKind.Pong:
                OnPong(data);
                break;
            case StreamMessageKind.MacInfo:
                if (WireJson.Decode<SignedMacInfo>(data) is { } signed && MacInfoVerifier.Verify(signed) is { } verified
                    && PeerFingerprint is { } key && key.AsSpan().SequenceEqual(verified.Fingerprint))
                    MacInfoReceived?.Invoke(verified);   // only a kind 18 this session's key signed speaks for its Mac
                break;
            case StreamMessageKind.Goodbye:
                goodbye = WireJson.Decode<Goodbye>(data) ?? new Goodbye { Reason = "" };
                break;
            case StreamMessageKind.Clipboard:
                if (shareClipboard && WireJson.Decode<ClipboardMessage>(data) is { Text: { Length: > 0 } text }) ClipboardTextReceived?.Invoke(text);
                break;
            case StreamMessageKind.MacMenu:
                if (WireJson.Decode<MacMenu>(data) is { } menu)
                {
                    if (menu.Answering is int token && menuWaits.TryRemove(token, out var wait)) wait.TrySetResult(menu);
                    else if (menu.Menus is not null) TopMenuReceived?.Invoke(menu);
                }
                break;
        }
        return ValueTask.CompletedTask;
    }

    void OnList(WindowList list)
    {
        MarkConnected();
        LastList = list;
        if (list.MacName.Length > 0) Name = list.MacName;
        WindowListReceived?.Invoke(list);
        _ = UpdateClipboardSubscriptionAsync();
        // The device starts on the Desktop, never on an empty panel (DiscoveryPolicy.autoDesktop): on
        // the first list, and when the Desktop or the watched window stopped. At most once every 10 s,
        // so a host that cannot start the Desktop does not loop.
        if (list.Active is StreamSource.None && list.Locked != true)
        {
            bool watchedGone = previousActive switch
            {
                StreamSource.None or StreamSource.Desktop => true,
                StreamSource.Window w => !list.Windows.Any(x => x.Id == w.Id),
                _ => false,
            };
            var now = StreamMessage.Now();
            if (watchedGone && now - lastAutoDesktop >= 10)
            {
                lastAutoDesktop = now;
                _ = Select(StreamSource.DesktopSource);
            }
        }
        previousActive = list.Active;
    }

    void OnPong(byte[] data)
    {
        // A Paste's receipt: its own 16 random bytes, not a time.
        if (data.Length == 16)
        {
            if (receiptWaits.TryRemove(Convert.ToHexString(data), out var w)) w.TrySetResult(true);
            return;
        }
        if (data.Length < 8) return;
        var sent = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(data));
        var rtt = (Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - sent) * 1000;
        if (double.IsFinite(rtt) && rtt >= 0) lock (statsGate) rtts.Add(Math.Min(rtt, 10_000));
    }

    async Task UpdateClipboardSubscriptionAsync()
    {
        if (!IsConnected) return;
        bool hostTakes = (LastList?.Clipboard ?? 0) >= 1;
        if (hostTakes && shareClipboard && !clipboardSubscribed)
        {
            clipboardSubscribed = true;
            await SendJsonAsync(StreamMessageKind.Clipboard, new ClipboardMessage()).ConfigureAwait(false);
        }
        else if (clipboardSubscribed && (!shareClipboard || !hostTakes))
        {
            clipboardSubscribed = false;
            if (hostTakes) await SendJsonAsync(StreamMessageKind.Clipboard, new ClipboardMessage { Stop = true }).ConfigureAwait(false);
        }
    }

    // MARK: Client → host

    public Task Select(StreamSource source) => SendJsonAsync(StreamMessageKind.SelectSource, source);
    public Task Launch(string bundleId) => SendJsonAsync(StreamMessageKind.LaunchApp, new LaunchApp(bundleId));
    public Task Command(uint windowId, string action) => SendJsonAsync(StreamMessageKind.WindowCommand, new WindowCommand(windowId, action));
    public Task SendViewport(Viewport v) => SendJsonAsync(StreamMessageKind.Viewport, v);
    public Task RequestKeyframe() => SendRawAsync(StreamMessageKind.KeyframeRequest, []);
    public Task NextDisplay() => SendRawAsync(StreamMessageKind.NextDisplay, []);

    public Task SendGesture(string gesture, int fingers) =>
        (LastList?.Gestures ?? 0) >= 1 ? SendJsonAsync(StreamMessageKind.Gesture, new TrackpadGesture { Gesture = gesture, Fingers = fingers }) : Task.CompletedTask;

    public Task SendInput(InputEvent e) => SendJsonAsync(StreamMessageKind.Input, e);

    /// <summary>A settings change: only the fields one control changed, with a strictly increasing token.</summary>
    public Task ChangeSettings(HostSettingsChange change)
    {
        change.Token = Interlocked.Increment(ref settingsToken);
        return SendJsonAsync(StreamMessageKind.ChangeSettings, change);
    }

    int NextMenuToken() => Interlocked.Increment(ref menuToken);

    /// <summary>One menu's current items (kind 27), answered by a kind 24 with `answering`; null after 3 s.</summary>
    public async Task<MacMenu?> FetchMenuAsync(int? version, string id, string title)
    {
        var token = NextMenuToken();
        var wait = new TaskCompletionSource<MacMenu>(TaskCreationOptions.RunContinuationsAsynchronously);
        menuWaits[token] = wait;
        await SendJsonAsync(StreamMessageKind.FetchMenu, new FetchMenu { Version = version, Id = id, Title = title, Token = token }).ConfigureAwait(false);
        var done = await Task.WhenAny(wait.Task, Task.Delay(3000)).ConfigureAwait(false);
        menuWaits.TryRemove(token, out _);
        return done == wait.Task ? wait.Task.Result : null;
    }

    /// <summary>Chooses one menu item (kind 25); true when the Mac says it pressed it.</summary>
    public async Task<MacMenu?> PressMenuItemAsync(int? version, string id, string title)
    {
        var token = NextMenuToken();
        var wait = new TaskCompletionSource<MacMenu>(TaskCreationOptions.RunContinuationsAsynchronously);
        menuWaits[token] = wait;
        await SendJsonAsync(StreamMessageKind.PressMenuItem, new PressMenuItem { Version = version, Id = id, Title = title, Token = token }).ConfigureAwait(false);
        var done = await Task.WhenAny(wait.Task, Task.Delay(3000)).ConfigureAwait(false);
        menuWaits.TryRemove(token, out _);
        return done == wait.Task ? wait.Task.Result : null;
    }

    /// <summary>
    /// Paste (ClipboardPolicy's receipt): this PC's text becomes the Mac's clipboard, then, once the
    /// Mac has read it (a 16-byte ping echoed back), ⌘V. Only while the Mac takes the clipboard.
    /// </summary>
    public async Task<bool> PasteAsync(string text)
    {
        if ((LastList?.Clipboard ?? 0) < 1 || text.Length == 0) return false;
        if (System.Text.Encoding.UTF8.GetByteCount(text) > ClipboardMessage.MaxTextBytes) return false;
        var payload = WireJson.Encode(new ClipboardMessage { Text = text });
        if (payload.Length > StreamMessage.MaxClientPayload) return false;
        await SendRawAsync(StreamMessageKind.Clipboard, payload).ConfigureAwait(false);
        clipboardSubscribed = clipboardSubscribed || shareClipboard;
        var receipt = RandomNumberGenerator.GetBytes(16);
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiptWaits[Convert.ToHexString(receipt)] = wait;
        await SendRawAsync(StreamMessageKind.Ping, receipt).ConfigureAwait(false);
        var limit = Math.Max(4000, 4 * Math.Max(0, LatestStats.RttMs));
        var done = await Task.WhenAny(wait.Task, Task.Delay(limit)).ConfigureAwait(false);
        receiptWaits.TryRemove(Convert.ToHexString(receipt), out _);
        if (done != wait.Task) return false;
        await Task.Delay(50).ConfigureAwait(false);
        const ushort v = 0x19;
        await SendInput(new InputEvent.Key(0xE3, true, Input.Modifiers.Command)).ConfigureAwait(false);
        await SendInput(new InputEvent.Key(v, true, Input.Modifiers.Command)).ConfigureAwait(false);
        await SendInput(new InputEvent.Key(v, false, Input.Modifiers.Command)).ConfigureAwait(false);
        await SendInput(new InputEvent.Key(0xE3, false, 0)).ConfigureAwait(false);
        return true;
    }

    public Task SendJsonAsync<T>(StreamMessageKind kind, T value) => SendRawAsync(kind, WireJson.Encode(value), value is InputEvent.Pointer { Action: PointerAction.Move });

    /// <summary>
    /// Queues a message for the one writer, in the order made. A pointer move still waiting when a
    /// newer move is queued behind it is dropped: latency beats a complete path.
    /// </summary>
    Task SendRawAsync(StreamMessageKind kind, byte[] payload, bool isMove = false)
    {
        if (life.IsCancellationRequested) return Task.CompletedTask;
        outgoing.Enqueue((kind, payload, isMove));
        outgoingSignal.Release();
        return Task.CompletedTask;
    }

    async Task WriteAsync()
    {
        try
        {
            while (true)
            {
                await outgoingSignal.WaitAsync(life.Token).ConfigureAwait(false);
                if (!outgoing.TryDequeue(out var item)) continue;
                if (item.IsMove && outgoing.TryPeek(out var next) && next.IsMove) continue;
                await connection!.SendAsync(item.Kind, item.Payload).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { await EndAsync(e.Message).ConfigureAwait(false); }
    }

    async Task EndAsync(string? error)
    {
        if (Interlocked.Exchange(ref ended, 1) == 1) return;
        Diagnostics.Log($"session: ended{(goodbye is not null ? $", goodbye \"{goodbye.Reason}\"" : "")}{(error is not null ? $", {error}" : "")}{(IsConnected ? "" : ", never connected")}");
        life.Cancel();
        foreach (var w in menuWaits.Values) w.TrySetCanceled();
        if (connection is { } c) await c.DisposeAsync().ConfigureAwait(false);
        Ended?.Invoke(new SessionEnd(goodbye, goodbye is null ? error : null, false, IsConnected));
        IsConnected = false;
    }

    /// <summary>Ends the session from this side (Disconnect).</summary>
    public async ValueTask DisposeAsync() => await EndAsync(null).ConfigureAwait(false);
}

/// <summary>Kind 18's check (SignedMacInfo.verified): the signature over the exact `info` bytes, a P-256 key, and its Mac ID.</summary>
public static class MacInfoVerifier
{
    public static VerifiedMacInfo? Verify(SignedMacInfo signed)
    {
        try
        {
            var bytes = Convert.FromBase64String(signed.Info);
            var point = Convert.FromBase64String(signed.Key);
            var sig = Convert.FromBase64String(signed.Sig);
            if (point.Length != 65 || point[0] != 0x04) return null;
            using var key = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = point[1..33], Y = point[33..] },
            });
            if (!key.VerifyData(bytes, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) return null;
            if (WireJson.Decode<MacInfo>(bytes) is not { } info) return null;
            var fp = Spki.Fingerprint(point);
            return info.MacId == Pairing.MacId.Make(fp) ? new VerifiedMacInfo(info, fp) : null;
        }
        catch (FormatException) { return null; }
        catch (CryptographicException) { return null; }
    }
}
