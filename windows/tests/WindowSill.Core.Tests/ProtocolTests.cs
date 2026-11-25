using System.Security.Cryptography;
using System.Text;
using WindowSill.Core.Input;
using WindowSill.Core.Pairing;
using WindowSill.Core.Text;
using WindowSill.Core.Video;
using WindowSill.Core.Wire;

namespace WindowSill.Core.Tests;

/// <summary>The vectors of Sill's docs/remote-access-plan.md §3.6, computed in Python there.</summary>
public class PairingVectorTests
{
    static readonly byte[] FpMac = Convert.FromHexString("348a629f5ceed032c3e8706ec47d9bfafb00fb4250b018dd965435ca50cb836e");
    static readonly byte[] FpDevice = Convert.FromHexString("263a4dbe41488fb87214b0032339dbb9f0c8da14c16dfcf13084bf3c2552eca5");

    [Fact]
    public void StandInFingerprintsAreTheirHashes()
    {
        Assert.Equal(FpMac, SHA256.HashData("mac"u8));
        Assert.Equal(FpDevice, SHA256.HashData("device"u8));
    }

    [Fact]
    public void CodeKeyAndProofs()
    {
        var key = PairingProof.CodeKey("482913557208", FpMac)!;
        Assert.Equal("e9baf879a1cc4ac8b21554df480b6c1621671319107c91e7cb05d154f649d31d", Convert.ToHexString(key).ToLowerInvariant());
        Assert.Equal("dk7PZj4vHsAxj--1u9Vg7ehSn8a1tWc0RCG46YpFVO8", Base64Url.Encode(PairingProof.DeviceProof(key, FpDevice, FpMac)));
        var proofM = PairingProof.MacProof(key, FpMac, FpDevice);
        Assert.Equal("6BmGWC9XT8J8OY8phhq9bASgoSnoWpRxBeqZtvRrWmk", Base64Url.Encode(proofM));
        Assert.True(PairingProof.IsValidMacProof(proofM, key, FpMac, FpDevice));
        Assert.False(PairingProof.IsValidMacProof(proofM, key, FpDevice, FpMac));   // swapped fingerprints fail
    }

    [Fact]
    public void QrProofs()
    {
        var secret = Enumerable.Repeat((byte)0x22, 16).ToArray();
        Assert.Equal("AyZAJqNTU5nSKEaHx6RZOf0K5dOeygR_8JSrCV_gNOo", Base64Url.Encode(PairingProof.DeviceProof(secret, FpDevice, FpMac)));
        Assert.Equal("XAX-uZPsq_Ax8fvI_sV7Ex0a-ROi19rI-FW-ykPh9TE", Base64Url.Encode(PairingProof.MacProof(secret, FpMac, FpDevice)));
    }

    [Fact]
    public void MacIdVector() => Assert.Equal("A3C5HR4RBV67YR21", MacId.Make(SHA256.HashData("example"u8)));

    [Fact]
    public void RecognitionTagVector()
    {
        var key = Enumerable.Repeat((byte)0x11, 32).ToArray();
        Assert.Equal("oaKjpKWmL4V47Ctm", RecognitionTag.Make(key, Convert.FromHexString("a1a2a3a4a5a6")));
        Assert.True(RecognitionTag.Matches("oaKjpKWmL4V47Ctm", key));
        Assert.False(RecognitionTag.Matches("oaKjpKWmL4V47Ctm", Enumerable.Repeat((byte)0x12, 32).ToArray()));
        Assert.False(RecognitionTag.Matches("not a tag", key));
    }

    [Fact]
    public void DammCatchesSubstitutionsAndTranspositions()
    {
        for (int n = 0; n < 2000; n++)
        {
            var code = PairingCode.Generate();
            Assert.Equal((code, PairingCode.Problem.None), PairingCode.Check(PairingCode.Grouped(code)));
            var chars = code.ToCharArray();
            int i = n % 12;
            chars[i] = (char)('0' + (chars[i] - '0' + 1 + n % 9) % 10);
            Assert.Equal(PairingCode.Problem.Typo, PairingCode.Check(new string(chars)).Problem);
            var swapped = code.ToCharArray();
            int j = n % 11;
            if (swapped[j] != swapped[j + 1])
            {
                (swapped[j], swapped[j + 1]) = (swapped[j + 1], swapped[j]);
                Assert.Equal(PairingCode.Problem.Typo, PairingCode.Check(new string(swapped)).Problem);
            }
        }
        Assert.Equal(PairingCode.Problem.Length, PairingCode.Check("1234").Problem);
        Assert.Equal("4829 1355 7208", PairingCode.Grouped("482913557208"));
    }

    [Fact]
    public void Base64UrlIsCanonical()
    {
        Assert.Equal("-_8", Base64Url.Encode([0xFB, 0xFF]));
        Assert.Equal(new byte[] { 0xFB, 0xFF }, Base64Url.Decode("-_8"));
        Assert.Null(Base64Url.Decode("+/8"));
        Assert.Null(Base64Url.Decode("-_8="));
        Assert.Null(Base64Url.Decode("-_9"));   // non-canonical trailing bits
        Assert.Null(Base64Url.Decode("a"));
    }

    [Fact]
    public void SpkiFingerprintMatchesDotNetsOwnEncoding()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var point = Spki.Point(key)!;
        Assert.Equal(key.ExportSubjectPublicKeyInfo(), Spki.Der(point));
        // On macOS .NET attaches a private key to a certificate through a keychain, which a
        // sandboxed run cannot open; Windows (the target) and Linux need none.
        if (OperatingSystem.IsMacOS()) return;
        using var identity = Identity.DeviceIdentity.Create();
        Assert.Equal(identity.Fingerprint, Spki.Fingerprint(identity.Certificate));
        Assert.True(identity.Certificate.HasPrivateKey);
    }

    [Fact]
    public void PairLinkParses()
    {
        var fp = SHA256.HashData("example"u8);
        var secret = Enumerable.Repeat((byte)7, 16).ToArray();
        var url = $"sill://pair?v=1&m={MacId.Make(fp)}&k={Base64Url.Encode(fp)}&s={Base64Url.Encode(secret)}&n=Tom%20%26%20Jerry&p=7455&a=100.101.102.103&a=%5Bfd7a%3A%3A1%5D%3A9000";
        var (link, failure, _) = PairLink.Parse(url);
        Assert.Equal(PairLink.Failure.None, failure);
        Assert.Equal("Tom & Jerry", link!.Name);
        Assert.Equal(7455, link.Port);
        Assert.Equal(2, link.Addresses.Count);
        Assert.Equal("[fd7a::1]:9000", link.Addresses[1].Text);
        Assert.Equal(PairLink.Failure.MacIdMismatch, PairLink.Parse(url.Replace(MacId.Make(fp), "0000000000000000")).Failure);
        Assert.Equal(PairLink.Failure.Version, PairLink.Parse(url.Replace("v=1", "v=2")).Failure);
        Assert.Equal(PairLink.Failure.NotALink, PairLink.Parse("https://example.com").Failure);
    }

    [Fact]
    public void HomeDoorTxt()
    {
        Assert.Equal(Pairing.HomeDoorTxt.Door.Plain, Pairing.HomeDoorTxt.FromTxt(new Dictionary<string, string?>()));
        Assert.Equal(Pairing.HomeDoorTxt.Door.Open, Pairing.HomeDoorTxt.FromTxt(new Dictionary<string, string?> { ["p"] = "0" }));
        Assert.Equal(Pairing.HomeDoorTxt.Door.PairingRequired, Pairing.HomeDoorTxt.FromTxt(new Dictionary<string, string?> { ["P"] = "1" }));
        Assert.Equal(Pairing.HomeDoorTxt.Door.PairingRequired, Pairing.HomeDoorTxt.FromTxt(new Dictionary<string, string?> { ["p"] = null }));
    }
}

public class WireTests
{
    static string Json<T>(T v) => Encoding.UTF8.GetString(WireJson.Encode(v));

    [Fact]
    public void HeaderRoundTrips()
    {
        var bytes = StreamMessage.Serialize(StreamMessageKind.Frame, [1, 2, 3], 1700000000.5, true);
        Assert.Equal(17, bytes.Length);
        var h = StreamMessage.ParseHeader(bytes)!.Value;
        Assert.Equal((StreamMessageKind.Frame, 1700000000.5, true, 3), (h.Kind, h.Timestamp, h.IsKeyframe, h.PayloadLength));
        bytes[0] = 99;
        Assert.Equal(StreamMessageKind.Unknown, StreamMessage.ParseHeader(bytes)!.Value.Kind);
    }

    [Fact]
    public void SwiftEnumShapes()
    {
        // The shapes Sill's own Python client writes (Scripts/sillclient.py).
        Assert.Equal("""{"desktop":{}}""", Json(StreamSource.DesktopSource));
        Assert.Equal("""{"none":{}}""", Json(StreamSource.NoneSource));
        Assert.Equal("""{"window":{"_0":42}}""", Json(StreamSource.OfWindow(42)));
        Assert.Equal("""{"pointer":{"_0":"leftDown","x":0.25,"y":0.5}}""", Json<InputEvent>(new InputEvent.Pointer(PointerAction.LeftDown, 0.25, 0.5)));
        Assert.Equal("""{"key":{"hidUsage":4,"down":true,"modifiers":1048576}}""", Json<InputEvent>(new InputEvent.Key(4, true, Modifiers.Command)));
        Assert.Equal(new InputEvent.Text("h\u00e9"), WireJson.Decode<InputEvent>(WireJson.Encode<InputEvent>(new InputEvent.Text("h\u00e9"))));
        Assert.Equal("""{"scrollGesture":{"_0":"began","x":0.5,"y":0.5}}""", Json<InputEvent>(new InputEvent.ScrollGesture(ScrollPhase.Began, 0.5, 0.5)));
        Assert.Equal("""{"scroll":{"x":0.5,"y":0.5,"dx":0,"dy":0.1}}""", Json<InputEvent>(new InputEvent.Scroll(0.5, 0.5, 0, 0.1)));
        Assert.Equal(StreamSource.OfWindow(7), WireJson.Decode<StreamSource>("""{"window":{"_0":7}}"""u8));
    }

    [Fact]
    public void KeysAreSwiftsAndNilIsLeftOut()
    {
        Assert.Equal("""{"token":3,"maxFPS":120}""", Json(new HostSettingsChange { Token = 3, MaxFps = 120 }));
        Assert.Equal("""{}""", Json(new ClipboardMessage()));
        Assert.Equal("""{"stop":true}""", Json(new ClipboardMessage { Stop = true }));
        Assert.Equal("""{"bundleID":"com.apple.Safari"}""", Json(new LaunchApp("com.apple.Safari")));
        Assert.Equal("""{"width":800,"height":600,"fps":60}""", Json(Viewport.Held(800, 600, null, 60)!));
        Assert.Equal("""{"v":1,"method":"ask","proof":"","name":"PC"}""", Json(new PairRequest { Method = "ask", Name = "PC" }));
        var hello = Json(new Hello { AppVersion = "0.1.0", Protocol = 1 });
        Assert.Equal("""{"appVersion":"0.1.0","protocol":1}""", hello);
    }

    [Fact]
    public void DecodesAHostWindowListWithUnknownKeys()
    {
        var json = """
            {"macName":"Studio","windows":[{"id":5,"title":"Docs","appName":"Safari","bundleID":"com.apple.Safari","width":800,"height":600}],
             "active":{"window":{"_0":5}},"launchID":"abc","hostVersion":"0.9","protocol":1,"gestures":1,"clipboard":1,"keyRepeat":1,
             "desktopDisplays":2,"desktopDisplay":1,"aFieldFromTheFuture":{"x":1}}
            """u8;
        var list = WireJson.Decode<WindowList>(json)!;
        Assert.Equal("Studio", list.MacName);
        Assert.Equal("com.apple.Safari", list.Windows[0].BundleId);
        Assert.Equal(StreamSource.OfWindow(5), list.Active);
        Assert.Equal(1, list.KeyRepeat);
        var settings = WireJson.Decode<HostSettingsState>("""{"settings":{"maxFPS":120,"bitrate":15000000,"captureScale":2,"prioritizeSpeed":false,"virtualDisplay":true},"persistent":true,"virtualDisplayAvailable":true,"softwareEncoder":false}"""u8)!;
        Assert.Equal(120, settings.Settings.MaxFps);
        Assert.Null(settings.Settings.SendAudio);
        Assert.Null(WireJson.Decode<WindowList>("not json"u8));
    }

    [Fact]
    public void Blobs()
    {
        byte[] icon = [0, 3, (byte)'a', (byte)'.', (byte)'b', 0x89, 0x50];
        var decoded = ImageBlob.DecodeIcon(icon)!.Value;
        Assert.Equal("a.b", decoded.BundleId);
        Assert.Equal(new byte[] { 0x89, 0x50 }, decoded.Png);
        byte[] thumb = [0, 0, 1, 0, 0xFF, 0xD8];
        Assert.Equal(256u, ImageBlob.DecodeThumbnail(thumb)!.Value.WindowId);
        var ps = new ParameterSets(4, [[1, 2], [3]]);
        Assert.True(ps.SameAs(ParameterSets.Decode(ps.Encoded())));
    }

    [Fact]
    public void SignedMacInfoVerifies()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var point = Spki.Point(key)!;
        var info = new MacInfo { MacId = MacId.Make(Spki.Fingerprint(point)), Name = "Studio", IssuedAt = 1, RemotePort = 7455 };
        var bytes = WireJson.Encode(info);
        var sig = key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var signed = new SignedMacInfo { Info = Convert.ToBase64String(bytes), Key = Convert.ToBase64String(point), Sig = Convert.ToBase64String(sig) };
        Assert.Equal("Studio", Session.MacInfoVerifier.Verify(signed)!.Info.Name);
        bytes[5] ^= 1;
        signed.Info = Convert.ToBase64String(bytes);
        Assert.Null(Session.MacInfoVerifier.Verify(signed));
    }
}

public class TextTests
{
    [Theory]
    [InlineData("100.101.102.103", "100.101.102.103", null)]
    [InlineData("mac-mini.tail1234.ts.net:9000", "mac-mini.tail1234.ts.net", 9000)]
    [InlineData("[fd7a:115c:a1e0::1234]:7455", "fd7a:115c:a1e0::1234", 7455)]
    [InlineData("FD7A::1:7455", "fd7a::1:7455", null)]
    [InlineData("::ffff:10.0.0.1", "10.0.0.1", null)]
    [InlineData("  localhost  ", "localhost", null)]
    public void AddressesAccepted(string raw, string host, int? port)
    {
        var (a, f) = AddressParser.Parse(raw);
        Assert.Equal(AddressParser.Failure.None, f);
        Assert.Equal(host, a!.Host);
        Assert.Equal(port, a.Port);
    }

    [Theory]
    [InlineData("", AddressParser.Failure.Empty)]
    [InlineData("1.2.3", AddressParser.Failure.IPv4)]
    [InlineData("100.1", AddressParser.Failure.IPv4)]
    [InlineData("0x64.0x65.1.2", AddressParser.Failure.IPv4)]
    [InlineData("01.2.3.4", AddressParser.Failure.IPv4)]
    [InlineData("256.1.1.1", AddressParser.Failure.IPv4)]
    [InlineData("fe80::1%en0", AddressParser.Failure.Zone)]
    [InlineData("a b", AddressParser.Failure.Malformed)]
    [InlineData("host:0", AddressParser.Failure.Port)]
    [InlineData("host:65536", AddressParser.Failure.Port)]
    [InlineData("-bad.example", AddressParser.Failure.Name)]
    [InlineData("[1.2.3.4]", AddressParser.Failure.IPv6)]
    [InlineData("sill://pair?v=1", AddressParser.Failure.PairingLink)]
    public void AddressesRefused(string raw, AddressParser.Failure expected) => Assert.Equal(expected, AddressParser.Parse(raw).Failure);

    [Fact]
    public void SafeTextCleans()
    {
        Assert.Equal("iPad Pro", SafeText.Label("  iPad\n‮Pro\t "));
        Assert.Equal("ab", SafeText.Label("a​b"));
        Assert.Equal(64, SafeText.Label(new string('x', 100)).Length);
    }

    [Fact]
    public void Versions()
    {
        Assert.Equal(SillVersion.Parse("0.4"), SillVersion.Parse("v0.4.0"));
        Assert.True(SillVersion.Parse("0.10")!.CompareTo(SillVersion.Parse("0.9")) > 0);
        Assert.Equal("1.2.3", SillVersion.Parse("1.2.3-beta.1")!.ToString());
        Assert.Null(SillVersion.Parse("beta"));
    }

    [Fact]
    public void TextScaleTitles()
    {
        Assert.Equal("Off", TextScale.Title(TextScale.Off));
        Assert.Equal("1.25×", TextScale.Title(1.25));
        Assert.Equal("1×", TextScale.Title(1.0));
    }
}

public class InputTests
{
    [Fact]
    public void WindowsLayoutMakesCtrlCommand()
    {
        var k = new KeyboardTranslator { HostKeyRepeat = 1 };
        var (down, _) = k.KeyDown(0xA2, 0x1D, false, false);   // left Ctrl
        Assert.Equal(new InputEvent.Key(0xE3, true, Modifiers.Command), down.Single());
        var (c, handled) = k.KeyDown(0x43, 0x2E, false, false);   // C
        Assert.True(handled);
        Assert.Equal(new InputEvent.Key(0x06, true, Modifiers.Command), c.Single());
        Assert.Empty(k.KeyDown(0x43, 0x2E, false, true).Events);   // this PC's repeat is the Mac's to make
        Assert.Equal(new InputEvent.Key(0x06, false, Modifiers.Command), k.KeyUp(0x43, 0x2E, false).Single());
        Assert.Equal(new InputEvent.Key(0xE3, false, 0), k.KeyUp(0xA2, 0x1D, false).Single());
    }

    [Fact]
    public void MacLayoutKeepsLabels()
    {
        var k = new KeyboardTranslator { HostKeyRepeat = 1, Layout = ModifierLayout.Mac };
        Assert.Equal((ushort)0xE0, ((InputEvent.Key)k.KeyDown(0x11, 0x1D, false, false).Events.Single()).HidUsage);
        Assert.Equal((ushort)0xE6, ((InputEvent.Key)k.KeyDown(0x12, 0x38, true, false).Events.Single()).HidUsage);   // right Alt
    }

    [Fact]
    public void AnOlderMacGetsCharactersAsText()
    {
        var k = new KeyboardTranslator { HostKeyRepeat = null };
        var (events, handled) = k.KeyDown(0x41, 0x1E, false, false);
        Assert.False(handled);
        Assert.Empty(events);
        Assert.Equal(new InputEvent.Text("a"), k.Text("a"));
        var (enter, enterHandled) = k.KeyDown(0x0D, 0x1C, false, false);
        Assert.True(enterHandled);
        Assert.Equal(2, enter.Count);   // down and up at once
        Assert.Equal((ushort)0x58, ((InputEvent.Key)k.KeyDown(0x0D, 0x1C, true, false).Events[0]).HidUsage);   // keypad Enter
    }

    [Fact]
    public void ReleaseAllLetsGo()
    {
        var k = new KeyboardTranslator { HostKeyRepeat = 1 };
        k.KeyDown(0xA0, 0x2A, false, false);
        k.KeyDown(0x41, 0x1E, false, false);
        Assert.Equal(2, k.ReleaseAll().Count);
        Assert.Equal(0UL, k.HeldModifiers);
    }

    [Fact]
    public void PointerMath()
    {
        var rect = Core.Input.PointerMath.FittedRect(1000, 500, 1920, 1080);
        Assert.Equal(500 * 1920 / 1080.0, rect.Width, 6);
        Assert.Equal((0.5, 0.5), Core.Input.PointerMath.Normalize(500, 250, rect, false)!.Value);
        Assert.Null(Core.Input.PointerMath.Normalize(1, 250, rect, false));
        Assert.Equal((0.0, 0.5), Core.Input.PointerMath.Normalize(1, 250, rect, true)!.Value);
        var (dx, dy) = Core.Input.PointerMath.WheelToScroll(120, false, 800, 480);
        Assert.Equal(0, dx);
        Assert.Equal(0.1, dy, 6);
    }
}

public class HevcTests
{
    // Made with ffmpeg + libx265 from a 1512×982 test pattern (982 is not a multiple of 8, so the
    // SPS carries a conformance window).
    const string Sps420 = "420101016000000300900000030000030078a002f4803d9f596566924caf016808000003000800000300f040";
    const string Sps444 = "4201010408000003009e0800000300007890005e9007b3ef2cacd24995e02dc08080010000030001000003001e08";

    [Fact]
    public void SpsSize()
    {
        Assert.Equal((1512, 982), Hevc.SpsSize(Convert.FromHexString(Sps420)));
        Assert.Equal((1512, 982), Hevc.SpsSize(Convert.FromHexString(Sps444)));
        Assert.Null(Hevc.SpsSize([0x40, 0x01, 0x0c]));   // a VPS
    }

    [Fact]
    public void AnnexB()
    {
        byte[] au = [0, 0, 0, 2, 0x26, 0x01, 0, 0, 0, 1, 0x02];
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0x26, 0x01, 0, 0, 0, 1, 0x02 }, Hevc.ToAnnexB(au, 4));
        Assert.Equal(new byte[] { 0, 0, 0, 1, 9, 0, 0, 0, 1, 0x26, 0x01, 0, 0, 0, 1, 0x02 }, Hevc.ToAnnexB(au, 4, [[9]]));
        Assert.Null(Hevc.ToAnnexB([0, 0, 0, 9, 1], 4));   // a length past the end
    }
}

public class DiscoveryTests
{
    static Session.DiscoveredMac Row(string name, params (string, string?)[] txt) =>
        new(name, name, "10.0.0.2", 7454, txt.ToDictionary(t => t.Item1, t => t.Item2));

    [Fact]
    public void TheDialTable()
    {
        var saved = new Session.SavedMac { MacId = "X" };
        Assert.Equal(Session.HomeDial.Pinned, Session.DiscoveryPolicy.ForClick(HomeDoorTxt.Door.PairingRequired, saved, false));
        Assert.Equal(Session.HomeDial.Pinned, Session.DiscoveryPolicy.ForClick(HomeDoorTxt.Door.Open, saved, false));
        Assert.Equal(Session.HomeDial.AskAnyKey, Session.DiscoveryPolicy.ForClick(HomeDoorTxt.Door.PairingRequired, null, false));
        Assert.Equal(Session.HomeDial.AnyKey, Session.DiscoveryPolicy.ForClick(HomeDoorTxt.Door.Open, null, false));
        Assert.Equal(Session.HomeDial.UpdateSill, Session.DiscoveryPolicy.ForClick(HomeDoorTxt.Door.Plain, null, false));
        Assert.Equal(Session.HomeDial.Plain, Session.DiscoveryPolicy.ForClick(HomeDoorTxt.Door.Plain, null, true));
        // A saved Mac is never dialed plain, whatever its record says now (no downgrade).
        Assert.Equal(Session.HomeDial.UpdateSill, Session.DiscoveryPolicy.ForClick(HomeDoorTxt.Door.Plain, saved, true));
        saved.Revoked = true;
        Assert.Equal(Session.HomeDial.AskPinned, Session.DiscoveryPolicy.ForClick(HomeDoorTxt.Door.PairingRequired, saved, false));
    }

    [Fact]
    public void ARowIsASavedMacByItsTag()
    {
        var key = Enumerable.Repeat((byte)0x11, 32).ToArray();
        var saved = new Session.SavedMac { MacId = "A", RecognitionKey = Base64Url.Encode(key), BonjourName = "Old Name" };
        var other = new Session.SavedMac { MacId = "B", RecognitionKey = Base64Url.Encode(new byte[32]) };
        Assert.Same(saved, Session.DiscoveryPolicy.SavedFor(Row("Mac (2)", ("r", RecognitionTag.Make(key)), ("p", "1")), [other, saved]));
        Assert.Same(saved, Session.DiscoveryPolicy.SavedFor(Row("Old Name", ("p", "1")), [other, saved]));
        Assert.Null(Session.DiscoveryPolicy.SavedFor(Row("Stranger", ("r", RecognitionTag.Make(new byte[32].Select(_ => (byte)9).ToArray()))), [saved]));
    }
}
