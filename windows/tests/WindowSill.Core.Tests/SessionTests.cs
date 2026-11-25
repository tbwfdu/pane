using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using WindowSill.Core.Net;
using WindowSill.Core.Session;
using WindowSill.Core.Wire;

namespace WindowSill.Core.Tests;

/// <summary>
/// A session against a loopback stand-in for a Sill host's plain home door: what a synthetic SillHost
/// sends first (a window list, settings, parameter sets, a keyframe), then a goodbye.
/// </summary>
public class SessionTests
{
    sealed class FakeHost : IAsyncDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        public ConcurrentQueue<(StreamMessageKind Kind, byte[] Payload)> Received { get; } = new();
        public TaskCompletionSource<NetworkStream> Accepted { get; } = new();
        TcpClient? client;

        public FakeHost()
        {
            listener.Start();
            _ = AcceptAsync();
        }

        async Task AcceptAsync()
        {
            client = await listener.AcceptTcpClientAsync();
            var s = client.GetStream();
            Accepted.SetResult(s);
            var header = new byte[StreamMessage.HeaderLength];
            try
            {
                while (true)
                {
                    await s.ReadExactlyAsync(header);
                    var h = StreamMessage.ParseHeader(header)!.Value;
                    var payload = new byte[h.PayloadLength];
                    await s.ReadExactlyAsync(payload);
                    Received.Enqueue((h.Kind, payload));
                    if (h.Kind == StreamMessageKind.Ping && payload.Length >= 8)
                        await s.WriteAsync(StreamMessage.Serialize(StreamMessageKind.Pong, payload));
                }
            }
            catch (Exception) { }
        }

        public static Task Send(NetworkStream s, StreamMessageKind kind, byte[] payload, bool key = false) =>
            s.WriteAsync(StreamMessage.Serialize(kind, payload, isKeyframe: key)).AsTask();

        public async ValueTask DisposeAsync()
        {
            client?.Dispose();
            listener.Stop();
            await Task.CompletedTask;
        }
    }

    static async Task<T> Within<T>(Task<T> task, int ms = 5000)
    {
        var done = await Task.WhenAny(task, Task.Delay(ms));
        Assert.True(done == task, "timed out");
        return await task;
    }

    static async Task Until(Func<bool> condition, int ms = 5000)
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 - start < ms, "timed out");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task AFullSessionAgainstAPlainDoor()
    {
        await using var host = new FakeHost();
        var session = new StreamSession(new Endpoint("127.0.0.1", host.Port, "test"), new Trust.Plain(), "Test Mac", null, null);
        var lists = new TaskCompletionSource<WindowList>();
        var settings = new TaskCompletionSource<HostSettingsState>();
        var frames = new TaskCompletionSource<(byte[], bool)>();
        var ended = new TaskCompletionSource<SessionEnd>();
        ParameterSets? ps = null;
        session.WindowListReceived += l => lists.TrySetResult(l);
        session.SettingsReceived += s => settings.TrySetResult(s);
        session.ParameterSetsReceived += p => ps = p;
        session.FrameReceived += (d, k, _) => frames.TrySetResult((d, k));
        session.Ended += e => ended.TrySetResult(e);
        session.ShareClipboard = true;

        await session.StartAsync();
        session.StartReading();
        var s = await Within(host.Accepted.Task);
        Assert.True(session.IsConnected);   // a plain door is connected at once

        // The hello is the first message, before anything else.
        await Until(() => !host.Received.IsEmpty);
        Assert.True(host.Received.TryPeek(out var first));
        Assert.Equal(StreamMessageKind.Hello, first.Kind);
        var hello = WireJson.Decode<Hello>(first.Payload)!;
        Assert.Equal(1, hello.Protocol);
        Assert.Null(hello.Audio);   // no codec listed: the Mac sends no sound

        await FakeHost.Send(s, StreamMessageKind.WindowList, Encoding.UTF8.GetBytes(
            """{"macName":"Studio","windows":[{"id":5,"title":"Docs","appName":"Safari","bundleID":"com.apple.Safari","width":800,"height":600}],"active":{"none":{}},"clipboard":1,"keyRepeat":1}"""));
        await FakeHost.Send(s, StreamMessageKind.HostSettings, Encoding.UTF8.GetBytes(
            """{"settings":{"maxFPS":60,"bitrate":15000000,"captureScale":2,"prioritizeSpeed":false,"virtualDisplay":false},"persistent":true,"virtualDisplayAvailable":false,"softwareEncoder":true}"""));
        await FakeHost.Send(s, StreamMessageKind.ParameterSets, new ParameterSets(4, [[0x40, 1], [0x42, 1], [0x44, 1]]).Encoded());
        await FakeHost.Send(s, StreamMessageKind.Frame, [0, 0, 0, 2, 0x26, 0x01], key: true);
        await FakeHost.Send(s, (StreamMessageKind)200, [1, 2, 3]);   // a kind from the future is skipped

        var list = await Within(lists.Task);
        Assert.Equal("Studio", list.MacName);
        Assert.Equal("Studio", session.Name);
        Assert.Equal(60, (await Within(settings.Task)).Settings.MaxFps);
        var (frame, keyframe) = await Within(frames.Task);
        Assert.True(keyframe);
        Assert.Equal(6, frame.Length);
        Assert.Equal(3, ps!.Sets.Count);

        // Nothing streams on the first list: the device asks for the Desktop by itself; it asks for
        // the menus' top level once admitted, and subscribes to the clipboard the Mac offers.
        await Until(() => host.Received.Any(m => m.Kind == StreamMessageKind.SelectSource));
        Assert.Equal("""{"desktop":{}}""", Encoding.UTF8.GetString(host.Received.First(m => m.Kind == StreamMessageKind.SelectSource).Payload));
        Assert.Contains(host.Received, m => m.Kind == StreamMessageKind.FetchMenu);
        await Until(() => host.Received.Any(m => m.Kind == StreamMessageKind.Clipboard));
        Assert.Equal("{}", Encoding.UTF8.GetString(host.Received.First(m => m.Kind == StreamMessageKind.Clipboard).Payload));

        // Input goes out in order; settings carry increasing tokens.
        await session.SendInput(new InputEvent.Pointer(PointerAction.LeftDown, 0.5, 0.5));
        await session.SendInput(new InputEvent.Pointer(PointerAction.LeftUp, 0.5, 0.5));
        await session.ChangeSettings(new HostSettingsChange { MaxFps = 120 });
        await session.ChangeSettings(new HostSettingsChange { MaxFps = 60 });
        await Until(() => host.Received.Count(m => m.Kind == StreamMessageKind.ChangeSettings) == 2);
        var inputs = host.Received.Where(m => m.Kind == StreamMessageKind.Input).Select(m => Encoding.UTF8.GetString(m.Payload)).ToList();
        Assert.Contains("leftDown", inputs[0]);
        Assert.Contains("leftUp", inputs[1]);
        var tokens = host.Received.Where(m => m.Kind == StreamMessageKind.ChangeSettings)
            .Select(m => WireJson.Decode<HostSettingsChange>(m.Payload)!.Token!.Value).ToList();
        Assert.True(tokens[1] > tokens[0]);

        // Pings come, and their pongs give a round trip; a client stats report follows within a second or so.
        await Until(() => host.Received.Any(m => m.Kind == StreamMessageKind.ClientStats), 3000);

        // The Mac quits: its goodbye, then the close, end the session with its reason.
        await FakeHost.Send(s, StreamMessageKind.Goodbye, Encoding.UTF8.GetBytes("""{"reason":"quit"}"""));
        s.Socket.Shutdown(SocketShutdown.Both);
        var end = await Within(ended.Task);
        Assert.Equal("quit", end.Goodbye!.Reason);
        Assert.True(end.WasConnected);
        Assert.True(Text.GoodbyePolicy.For(end.Goodbye, "Studio", saved: true).Reconnect);
    }

    [Fact]
    public async Task AnOversizedHeaderEndsTheSession()
    {
        await using var host = new FakeHost();
        var session = new StreamSession(new Endpoint("127.0.0.1", host.Port, "test"), new Trust.Plain(), "Test Mac", null, null);
        var ended = new TaskCompletionSource<SessionEnd>();
        session.Ended += e => ended.TrySetResult(e);
        await session.StartAsync();
        session.StartReading();
        var s = await Within(host.Accepted.Task);
        var header = StreamMessage.Serialize(StreamMessageKind.WindowList, []);
        header[10] = 0x7F;   // announces ~2 GB
        await s.WriteAsync(header);
        var end = await Within(ended.Task);
        Assert.NotNull(end.Error);
    }
}

public class ConnectorTests
{
    [Fact]
    public async Task AClickOnADevelopmentHostThenDisconnect()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = listener.AcceptTcpClientAsync();
        var dir = Path.Combine(Path.GetTempPath(), "ws-test-" + Guid.NewGuid().ToString("N"));
        var store = new SavedMacStore(Path.Combine(dir, "saved.json"));
        var connector = NewConnector(store);
        var statuses = new ConcurrentQueue<string>();
        var started = new TaskCompletionSource<StreamSession>();
        var ended = new TaskCompletionSource<Text.GoodbyePolicy.Outcome>();
        connector.StatusChanged += statuses.Enqueue;
        connector.SessionStarted += s => started.TrySetResult(s);
        connector.SessionEnded += (_, _, o) => ended.TrySetResult(o);
        var row = new DiscoveredMac("row", "Dev Mac", "127.0.0.1", port, new Dictionary<string, string?>());

        // A plain door is refused unless this PC allows development hosts.
        await connector.ClickRowAsync(row);
        Assert.Contains(statuses, s => s.Contains("too old"));
        connector.AllowPlainHosts = true;
        await connector.ClickRowAsync(row);
        var session = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var client = await accepted.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Dev Mac", session.Name);

        await connector.DisconnectAsync();
        var outcome = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(outcome.Reconnect);
        Assert.Contains(statuses, s => s == "Disconnected from Dev Mac.");
        Assert.Null(connector.Session);
        listener.Stop();
    }

    static Connector NewConnector(SavedMacStore store)
    {
        // DeviceIdentity needs a keychain on macOS (sandboxed runs have none); a plain door never uses it.
        Identity.DeviceIdentity? id = null;
        if (!OperatingSystem.IsMacOS()) id = Identity.DeviceIdentity.Create();
        return new Connector(id!, store, "Test PC", "Windows PC");
    }
}
