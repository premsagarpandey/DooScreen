using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using DooScreen.Core.Models;
using DooScreen.Core.Protocol;
using DooScreen.Core.Services;
using DooScreen.DisplayDriver;
using DooScreen.Encoder;
using DooScreen.Input;
using DooScreen.Usb;
using Xunit;

namespace DooScreen.Tests;

public sealed class ProtocolCodecTests
{
    [Fact]
    public async Task RoundTrip_JsonAndVideoFrame_PreservesAllFields()
    {
        using var ms = new MemoryStream();
        var hello = new HelloMessage("android", "1.0.0", ProtocolConstants.Version, "ABC123");
        byte[] helloBytes = ProtocolCodec.EncodeJson(MessageType.Hello, 42, 7, 123456L, hello);
        byte[] annexB = { 0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0x00, 0x1F, 0x00, 0x00, 0x00, 0x01, 0x65, 0x88 };
        byte[] videoBytes = ProtocolCodec.EncodeVideoFrame(42, 8, 999999L, 1280, 720, FrameFlags.Keyframe | FrameFlags.CodecConfig, annexB);

        ms.Write(helloBytes);
        ms.Write(videoBytes);
        ms.Position = 0;

        var f1 = await ProtocolCodec.ReadFrameAsync(ms, null, CancellationToken.None);
        Assert.NotNull(f1);
        Assert.Equal(MessageType.Hello, f1!.Type);
        Assert.Equal(42u, f1.SessionId);
        Assert.Equal(7u, f1.SequenceNumber);
        Assert.Equal(123456L, f1.TimestampUs);
        Assert.Equal("android", ProtocolCodec.DecodeJson<HelloMessage>(f1.Payload).ClientRole);

        var f2 = await ProtocolCodec.ReadFrameAsync(ms, 42u, CancellationToken.None);
        Assert.NotNull(f2);
        Assert.Equal(MessageType.VideoFrame, f2!.Type);
        Assert.True(f2.Flags.HasFlag(FrameFlags.Keyframe));
        Assert.True(f2.Flags.HasFlag(FrameFlags.CodecConfig));
        var decoded = ProtocolCodec.DecodeVideoFrame(f2.Payload);
        Assert.Equal(1280, decoded.Width);
        Assert.Equal(720, decoded.Height);
        Assert.Equal(annexB, decoded.AnnexBData);
    }

    [Fact]
    public async Task Rejects_BadMagic_BadVersion_OversizedPayload_AndStaleSession()
    {
        // Bad magic
        byte[] badMagic = new byte[ProtocolConstants.HeaderSizeBytes];
        badMagic[0] = (byte)'X';
        await Assert.ThrowsAsync<DooScreen.Core.Protocol.ProtocolViolationException>(() =>
            ProtocolCodec.ReadFrameAsync(new MemoryStream(badMagic), null, CancellationToken.None).AsTask());

        // Bad version
        byte[] badVer = ProtocolCodec.EncodeJson(MessageType.Ping, 1, 1, 0, new PingPongMessage(0));
        badVer[4] = 99;
        await Assert.ThrowsAsync<DooScreen.Core.Protocol.ProtocolViolationException>(() =>
            ProtocolCodec.ReadFrameAsync(new MemoryStream(badVer), null, CancellationToken.None).AsTask());

        // Oversized ping payload
        byte[] hugePing = new byte[ProtocolConstants.HeaderSizeBytes];
        ProtocolCodec.WriteHeader(hugePing, MessageType.Ping, FrameFlags.None, 1, 1, 0, 10);
        BinaryPrimitives.WriteUInt32BigEndian(hugePing.AsSpan(24, 4), (uint)(ProtocolConstants.MaxPingPayloadBytes + 1));
        await Assert.ThrowsAsync<DooScreen.Core.Protocol.ProtocolViolationException>(() =>
            ProtocolCodec.ReadFrameAsync(new MemoryStream(hugePing), null, CancellationToken.None).AsTask());

        // Stale session id
        byte[] stale = ProtocolCodec.EncodeJson(MessageType.StopDisplay, 999, 2, 0, new StopDisplayMessage("x"));
        await Assert.ThrowsAsync<DooScreen.Core.Protocol.ProtocolViolationException>(() =>
            ProtocolCodec.ReadFrameAsync(new MemoryStream(stale), 123u, CancellationToken.None).AsTask());

        // Malformed JSON converted cleanly to ProtocolViolationException
        var ex = Assert.Throws<DooScreen.Core.Protocol.ProtocolViolationException>(() =>
            ProtocolCodec.DecodeJson<HelloMessage>(System.Text.Encoding.UTF8.GetBytes("{not-valid-json")));
        Assert.Equal("MALFORMED_JSON", ex.Code);
    }
}

public sealed class AdbManagerTests
{
    [Theory]
    [InlineData("10BE123456ABC", true)]
    [InlineData("R5CX123ABCD", true)]
    [InlineData("192.168.1.42:5555", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("adb-123456-abc._adb-tls-connect._tcp", false)]
    [InlineData("emulator-5554", false)]
    [InlineData("abc;whoami", false)]
    [InlineData("abc && calc", false)]
    [InlineData("-s evil", false)]
    [InlineData("abc\"def", false)]
    [InlineData("ab", false)]
    [InlineData("", false)]
    public void IsPhysicalUsbSerial_BlocksWirelessEmulatorsAndInjections(string serial, bool expected)
    {
        Assert.Equal(expected, AdbManager.IsPhysicalUsbSerial(serial));
    }

    [Theory]
    [InlineData("com.dooscreen.client", true)]
    [InlineData("com.dooscreen.client;rm -rf /", false)]
    [InlineData("-bad", false)]
    public void IsValidPackageName_BlocksInjections(string pkg, bool expected)
    {
        Assert.Equal(expected, AdbManager.IsValidPackageName(pkg));
    }

    [Theory]
    [InlineData("com.dooscreen.client/.MainActivity", true)]
    [InlineData("com.dooscreen.client/.MainActivity && id", false)]
    [InlineData("no_slash", false)]
    public void IsValidComponentName_BlocksInjections(string comp, bool expected)
    {
        Assert.Equal(expected, AdbManager.IsValidComponentName(comp));
    }

    [Theory]
    [InlineData(@"C:\Tools\platform-tools\adb.exe", true)]
    [InlineData(@"C:\Windows\System32\cmd.exe", false)]
    [InlineData(@"\\evil-server\share\adb.exe", false)]
    [InlineData("//evil-server/share/adb.exe", false)]
    [InlineData("", false)]
    public void IsSafeCustomAdbPath_RejectsNonAdbAndUncPaths(string path, bool expected)
    {
        Assert.Equal(expected, AdbManager.IsSafeCustomAdbPath(path));
    }

    [Fact]
    public void UsbTetherDetector_IsSameSubnet_BlocksSpoofedPeer()
    {
        var mask = IPAddress.Parse("255.255.255.0");
        Assert.True(UsbTetherDetector.IsSameSubnet(IPAddress.Parse("172.31.237.10"), IPAddress.Parse("172.31.237.1"), mask));
        Assert.False(UsbTetherDetector.IsSameSubnet(IPAddress.Parse("172.31.237.10"), IPAddress.Parse("172.31.200.1"), mask));
        Assert.False(UsbTetherDetector.IsSameSubnet(IPAddress.Parse("192.168.42.10"), IPAddress.Parse("8.8.8.8"), mask));
    }

    [Fact]
    public void ParseDevicesOutput_ExcludesWirelessAndDetectsUnauthorized()
    {
        const string sample = """
            List of devices attached
            10BE998877ZZ   device product:PD2456 model:I2404 device:PD2456 transport_id:4
            192.168.1.25:5555 device product:wifi model:WiFiPhone transport_id:5
            AB12CD34EF     unauthorized transport_id:6
            """;

        var parsed = AdbManager.ParseDevicesOutput(sample);
        Assert.Equal(2, parsed.Count);
        Assert.True(parsed[0].IsAuthorized);
        Assert.Equal("I2404", parsed[0].Model);
        Assert.False(parsed[1].IsAuthorized);
        Assert.Contains("****", parsed[0].MaskedSerial);
    }
}

public sealed class AntiMirrorTopologyTests
{
    private static readonly MonitorDescriptor Primary = new(
        @"\\.\DISPLAY1", "Internal Panel", "Intel Iris Xe Graphics", @"PCI\VEN_8086",
        0, 0, 1920, 1080, 60, 1.25, IsPrimary: true, IsActive: true, IsVirtualAdapter: false, null);

    private static readonly VirtualAdapterStatus ReadyDriver = new(
        DriverState.Ready, "MttVDD", "Virtual Display Driver", "1.0", null, "Trusted", false, true, "OK");

    [Fact]
    public void Blocks_WhenDriverNotInstalled()
    {
        var notInstalled = ReadyDriver with { DriverState = DriverState.NotInstalled };
        var snap = WindowsCcdDisplayManager.EvaluateTopology(new[] { Primary }, notInstalled);
        Assert.Equal(VirtualMonitorState.None, snap.VirtualMonitorState);
        Assert.Null(snap.TargetVirtualMonitor);
        Assert.NotNull(snap.BlockingReason);
    }

    [Fact]
    public void Blocks_WhenVirtualDisplayDuplicatesPrimaryOrigin()
    {
        var cloned = new MonitorDescriptor(
            @"\\.\DISPLAY2", "Virtual Display", "Virtual Display Driver", @"ROOT\MttVDD",
            0, 0, 1920, 1080, 60, 1.0, IsPrimary: false, IsActive: true, IsVirtualAdapter: true, "MttVDD");

        var snap = WindowsCcdDisplayManager.EvaluateTopology(new[] { Primary, cloned }, ReadyDriver);
        Assert.Equal(VirtualMonitorState.DuplicateModeBlocked, snap.VirtualMonitorState);
        Assert.Null(snap.TargetVirtualMonitor);
    }

    [Fact]
    public void Allows_WhenVirtualDisplayIsIndependentAndExtended()
    {
        var extended = new MonitorDescriptor(
            @"\\.\DISPLAY2", "Virtual Display", "Virtual Display Driver", @"ROOT\MttVDD",
            1920, 0, 1280, 720, 30, 1.0, IsPrimary: false, IsActive: true, IsVirtualAdapter: true, "MttVDD");

        var snap = WindowsCcdDisplayManager.EvaluateTopology(new[] { Primary, extended }, ReadyDriver);
        Assert.Equal(VirtualMonitorState.ExtendedActive, snap.VirtualMonitorState);
        Assert.Equal(@"\\.\DISPLAY2", snap.TargetVirtualMonitor?.DeviceName);
        Assert.Null(snap.BlockingReason);
    }

    [Theory]
    [InlineData(DisplayPosition.Left, -964, 324)]
    [InlineData(DisplayPosition.Right, 1920, 324)]
    [InlineData(DisplayPosition.Top, 478, -432)]
    [InlineData(DisplayPosition.Bottom, 478, 1080)]
    public void ComputeAndInferMonitorPosition_CentersAllFourDirections(DisplayPosition pos, int expectedX, int expectedY)
    {
        var (x, y) = WindowsCcdDisplayManager.ComputeMonitorPosition(Primary, 964, 432, pos);
        Assert.Equal(expectedX, x);
        Assert.Equal(expectedY, y);

        var secondary = new MonitorDescriptor(
            @"\\.\DISPLAY5", "Virtual", "Virtual Display Driver", @"ROOT\MttVDD",
            x, y, 964, 432, 60, 1.0, IsPrimary: false, IsActive: true, IsVirtualAdapter: true, "MttVDD");
        Assert.Equal(pos, WindowsCcdDisplayManager.InferRelativePosition(Primary, secondary));
    }
}

public sealed class CoordinateMapperTests
{
    private static readonly MonitorDescriptor VirtualMon = new(
        @"\\.\DISPLAY2", "Virtual", "Virtual Display Driver", @"ROOT\MttVDD",
        1920, 0, 1280, 720, 30, 1.0, IsPrimary: false, IsActive: true, IsVirtualAdapter: true, "MttVDD");

    [Fact]
    public void FitMode_IgnoresPillarboxBars_AndMapsContentCenterAccurately()
    {
        // Phone 2408x1080 (~2.23:1) displaying 1280x720 (16:9 ~1.78:1) has left/right pillarbox bars.
        var barHit = CoordinateMapper.MapTouchToMonitor(0.02, 0.5, VirtualMon, 2408, 1080, ScaleMode.Fit, 0, 0, 3200, 1080);
        Assert.Null(barHit);

        var center = CoordinateMapper.MapTouchToMonitor(0.5, 0.5, VirtualMon, 2408, 1080, ScaleMode.Fit, 0, 0, 3200, 1080);
        Assert.NotNull(center);
        Assert.InRange(center!.Value.PixelX, 1920 + 635, 1920 + 645);
        Assert.InRange(center.Value.PixelY, 355, 365);
    }
}

public sealed class AdaptiveQualityControllerTests
{
    [Fact]
    public void ReducesBitrateAndFpsUnderPressure_ThenRecoversWhenStable()
    {
        var preset = QualityPreset.ForProfile(QualityProfile.Auto);
        var ctrl = new AdaptiveQualityController(preset);
        int startBitrate = ctrl.CurrentBitrateBps;

        ctrl.Update(queueDepth: 4, queueCapacity: 4, dropRateRatio: 0.25, encodeLatencyMs: 60);
        Assert.True(ctrl.CurrentBitrateBps < startBitrate);
        Assert.True(ctrl.CurrentFps < preset.TargetFps);
        Assert.True(ctrl.RequestKeyframe);

        int droppedBitrate = ctrl.CurrentBitrateBps;
        ctrl.Update(0, 4, 0, 10);
        ctrl.Update(0, 4, 0, 10);
        ctrl.Update(0, 4, 0, 10);
        Assert.True(ctrl.CurrentBitrateBps > droppedBitrate);
    }
}

public sealed class LoopbackSessionIntegrationTests
{
    private static async Task<(DstpSessionCrypto ClientCrypto, uint SessionId, string ClientId, string Sas)> CompleteClientEncryptedHandshakeAsync(
        NetworkStream stream,
        string clientId,
        byte[]? savedHostKey = null)
    {
        var helloFrame = await ProtocolCodec.ReadFrameAsync(stream, null, CancellationToken.None);
        Assert.NotNull(helloFrame);
        Assert.Equal(MessageType.Hello, helloFrame!.Type);
        uint sid = helloFrame.SessionId;
        var hostHello = ProtocolCodec.DecodeJson<HelloMessage>(helloFrame.Payload);
        byte[] hostNonce = Convert.FromBase64String(hostHello.RandomNonceB64);

        var (ecdh, pubB64, clientNonce) = DstpSessionCrypto.GenerateEphemeral();
        using var _ = ecdh;
        await stream.WriteAsync(ProtocolCodec.EncodeJson(
            MessageType.Hello, sid, 1, 0,
            new HelloMessage("android", "1.0.0", ProtocolConstants.Version, "test", pubB64, Convert.ToBase64String(clientNonce), clientId, "TestPhone")));

        var crypto = DstpSessionCrypto.Derive(
            isHost: false,
            localEcdh: ecdh,
            hostPubSpkiB64: hostHello.EphemeralPubKeySpkiB64,
            clientPubSpkiB64: pubB64,
            hostNonce16: hostNonce,
            clientNonce16: clientNonce,
            hostDeviceId: hostHello.DeviceId,
            clientDeviceId: clientId);

        string myProof = savedHostKey is not null ? crypto.ComputePairingProofHex(savedHostKey, "android") : string.Empty;
        await stream.WriteAsync(ProtocolCodec.EncodeJson(MessageType.PairProof, sid, 2, 0, new PairProofMessage(myProof), FrameFlags.None, crypto));
        return (crypto, sid, clientId, crypto.SasCode);
    }

    [Fact]
    public async Task DstpSessionCrypto_MatchesSas_EncryptsDecrypts_AndBlocksReplayOrTamper()
    {
        var (hostKp, hostPub, hostNonce) = DstpSessionCrypto.GenerateEphemeral();
        var (cliKp, cliPub, cliNonce) = DstpSessionCrypto.GenerateEphemeral();
        using var _1 = hostKp;
        using var _2 = cliKp;
        using var hostCrypto = DstpSessionCrypto.Derive(true, hostKp, hostPub, cliPub, hostNonce, cliNonce, "host-1", "cli-1");
        using var cliCrypto = DstpSessionCrypto.Derive(false, cliKp, hostPub, cliPub, hostNonce, cliNonce, "host-1", "cli-1");

        Assert.Equal(hostCrypto.SasCode, cliCrypto.SasCode);
        Assert.Equal(6, hostCrypto.SasCode.Length);

        byte[] psk = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        Assert.True(hostCrypto.VerifyPairingProofHex(psk, "android", cliCrypto.ComputePairingProofHex(psk, "android")));
        Assert.False(hostCrypto.VerifyPairingProofHex(psk, "android", hostCrypto.ComputePairingProofHex(psk, "host")));

        byte[] enc = ProtocolCodec.EncodeJson(MessageType.Ping, 77, 1, 999, new PingPongMessage(12345), FrameFlags.None, hostCrypto);
        var frame = await ProtocolCodec.ReadFrameAsync(new MemoryStream(enc), 77, CancellationToken.None, cliCrypto);
        Assert.NotNull(frame);
        Assert.Equal(12345, ProtocolCodec.DecodeJson<PingPongMessage>(frame!.Payload).EchoTimestampUs);

        // Replay of exact same packet MUST fail (counter <= lastRxCounter).
        await Assert.ThrowsAsync<DooScreen.Core.Protocol.ProtocolViolationException>(() =>
            ProtocolCodec.ReadFrameAsync(new MemoryStream(enc), 77, CancellationToken.None, cliCrypto).AsTask());

        // Header tamper (AAD mismatch) MUST fail.
        byte[] enc2 = ProtocolCodec.EncodeJson(MessageType.Ping, 77, 2, 999, new PingPongMessage(67890), FrameFlags.None, hostCrypto);
        enc2[15] ^= 0xFF; // flip sequence byte in header AAD
        await Assert.ThrowsAsync<DooScreen.Core.Protocol.ProtocolViolationException>(() =>
            ProtocolCodec.ReadFrameAsync(new MemoryStream(enc2), 77, CancellationToken.None, cliCrypto).AsTask());

        // Unencrypted downgrade attempt MUST fail.
        byte[] plain = ProtocolCodec.EncodeJson(MessageType.Ping, 77, 3, 999, new PingPongMessage(111));
        await Assert.ThrowsAsync<DooScreen.Core.Protocol.ProtocolViolationException>(() =>
            ProtocolCodec.ReadFrameAsync(new MemoryStream(plain), 77, CancellationToken.None, cliCrypto).AsTask());
    }

    private sealed class TempServerFixture : IDisposable
    {
        public string DirectoryPath { get; }
        public OfflineLogger Logger { get; }
        public PairingStore Store { get; }
        public LoopbackSessionServer Server { get; }
        public byte[]? PreSharedKey { get; }

        public TempServerFixture(int port, string? pairedPeerId = null, string? pairedPeerLabel = null)
        {
            DirectoryPath = Path.Combine(Path.GetTempPath(), $"dooscreen-test-{Guid.NewGuid():N}");
            Logger = new OfflineLogger(DirectoryPath);
            Store = new PairingStore(Logger, Path.Combine(DirectoryPath, "paired.json"));
            if (pairedPeerId is not null)
            {
                PreSharedKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
                Store.SavePeerKey(pairedPeerId, pairedPeerLabel ?? "Phone", PreSharedKey);
            }
            Server = new LoopbackSessionServer(Logger, port, pairingStore: Store);
        }

        public void Dispose()
        {
            Server.Dispose();
            Logger.Dispose();
            try { if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LoopbackServer_AutoResumesPairedDevice_AndPingPongsEncrypted()
    {
        const int port = 39183;
        using var fx = new TempServerFixture(port, "phone-paired-1", "iQOO Z10x");
        var handshaked = new TaskCompletionSource<ConnectedClientInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Server.ClientHandshaked += info => handshaked.TrySetResult(info);
        fx.Server.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var stream = client.GetStream();

        var (crypto, sid, _, _) = await CompleteClientEncryptedHandshakeAsync(stream, "phone-paired-1", fx.PreSharedKey);
        using var cryptoOwner = crypto;

        await stream.WriteAsync(ProtocolCodec.EncodeJson(
            MessageType.DeviceInfo, sid, 3, 0, new DeviceInfoMessage(
                "iQOO Z10x", "iQOO", "I2404", "16", "arm64-v8a", "USB-ADB-Reverse",
                2408, 1080, 120.0, 400, new[] { "c2.mtk.avc.decoder" }), FrameFlags.None, crypto));

        var clientInfo = await handshaked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("I2404", clientInfo.Model);

        // Concurrent high-rate video frames + control pings MUST never trigger REPLAY_DETECTED!
        byte[] dummyAnnexB = new byte[1024];
        dummyAnnexB[3] = 1;
        dummyAnnexB[4] = 0x41;
        var floodTask = Task.Run(() =>
        {
            for (int i = 0; i < 60; i++)
            {
                fx.Server.TryEnqueueVideoFrame(964, 432, FrameFlags.None, dummyAnnexB, i * 16_666L);
                if (i % 5 == 0)
                    _ = fx.Server.SendStopDisplayAsync("noop-ping"); // control queue jumps ahead of video queue!
            }
        });
        await floodTask;

        await stream.WriteAsync(ProtocolCodec.EncodeJson(MessageType.Ping, sid, 4, 4242, new PingPongMessage(4242), FrameFlags.None, crypto));
        bool gotPong = false;
        int rxFrames = 0;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !gotPong)
        {
            var f = await ProtocolCodec.ReadFrameAsync(stream, sid, CancellationToken.None, crypto);
            Assert.NotNull(f);
            rxFrames++;
            if (f!.Type == MessageType.Pong)
                gotPong = true;
        }
        Assert.True(gotPong);
        Assert.True(rxFrames > 5);
    }

    [Fact]
    public async Task LoopbackServer_RequiresSasPairing_ForUnpairedDevice_AndCommitsKey()
    {
        const int port = 39186;
        using var fx = new TempServerFixture(port);

        var sasTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Server.PairingRequired += (_, code) => sasTcs.TrySetResult(code);
        fx.Server.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var stream = client.GetStream();

        var (crypto, sid, _, clientSas) = await CompleteClientEncryptedHandshakeAsync(stream, "brand-new-phone", savedHostKey: null);
        using var _ = crypto;

        string hostSas = await sasTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(clientSas, hostSas);
        Assert.False(fx.Server.IsClientConnected); // Still blocked until both approve!

        // Both sides approve matching 6-digit code
        fx.Server.ApprovePendingPairing();
        await stream.WriteAsync(ProtocolCodec.EncodeJson(MessageType.PairConfirm, sid, 3, 0, new PairConfirmMessage(true), FrameFlags.None, crypto));

        bool gotCommit = false;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !gotCommit)
        {
            var f = await ProtocolCodec.ReadFrameAsync(stream, sid, CancellationToken.None, crypto);
            if (f?.Type == MessageType.PairCommit)
            {
                var commit = ProtocolCodec.DecodeJson<PairCommitMessage>(f.Payload);
                Assert.Equal(32, Convert.FromBase64String(commit.PairingKeyB64).Length);
                gotCommit = true;
            }
        }
        Assert.True(gotCommit);
        Assert.True(fx.Server.IsClientConnected);
        Assert.Equal(1, fx.Store.PeerCount);
    }

    [Fact]
    public async Task LoopbackServer_ClosesSession_IfNonHelloSentBeforeHello()
    {
        const int port = 39184;
        using var fx = new TempServerFixture(port);
        string? disconnectReason = null;
        var disconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Server.ClientDisconnected += r =>
        {
            disconnectReason = r;
            disconnected.TrySetResult(r);
        };
        fx.Server.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var stream = client.GetStream();

        var helloFrame = await ProtocolCodec.ReadFrameAsync(stream, null, CancellationToken.None);
        Assert.NotNull(helloFrame);
        uint sid = helloFrame!.SessionId;

        await stream.WriteAsync(ProtocolCodec.EncodeJson(
            MessageType.StopDisplay, sid, 1, 0, new StopDisplayMessage("spoof")));

        var reason = await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("EXPECTED_HELLO", disconnectReason ?? reason);
    }

    [Fact]
    public async Task LoopbackServer_RejectsSecondClient_WhileSessionActive()
    {
        const int port = 39185;
        using var fx = new TempServerFixture(port, "legit-phone", "Phone");
        var handshaked = new TaskCompletionSource<ConnectedClientInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Server.ClientHandshaked += info => handshaked.TrySetResult(info);
        fx.Server.Start();

        using var first = new TcpClient();
        await first.ConnectAsync(IPAddress.Loopback, port);
        using var s1 = first.GetStream();
        var (crypto, sid, _, _) = await CompleteClientEncryptedHandshakeAsync(s1, "legit-phone", fx.PreSharedKey);
        using var _ = crypto;
        await s1.WriteAsync(ProtocolCodec.EncodeJson(MessageType.DeviceInfo, sid, 3, 0, new DeviceInfoMessage(
            "Phone", "Test", "M1", "16", "arm64-v8a", "USB", 2400, 1080, 60, 400, new[] { "c2.avc" }), FrameFlags.None, crypto));
        await handshaked.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var second = new TcpClient();
        await second.ConnectAsync(IPAddress.Loopback, port);
        using var s2 = second.GetStream();
        s2.ReadTimeout = 2000;
        var secondFrame = await ProtocolCodec.ReadFrameAsync(s2, null, CancellationToken.None);
        Assert.Null(secondFrame); // Server closes rogue concurrent connection without interrupting first!
        Assert.True(fx.Server.IsClientConnected);
    }

    [Fact]
    public async Task LoopbackServer_SendDisconnectAndFlush_DeliversEncryptedHostAppClosed()
    {
        const int port = 39187;
        using var fx = new TempServerFixture(port, "phone-close-1", "Phone");
        var handshaked = new TaskCompletionSource<ConnectedClientInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Server.ClientHandshaked += info => handshaked.TrySetResult(info);
        fx.Server.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var stream = client.GetStream();
        var (crypto, sid, _, _) = await CompleteClientEncryptedHandshakeAsync(stream, "phone-close-1", fx.PreSharedKey);
        using var cryptoOwner = crypto;
        await stream.WriteAsync(ProtocolCodec.EncodeJson(MessageType.DeviceInfo, sid, 3, 0, new DeviceInfoMessage(
            "Phone", "Test", "M1", "16", "arm64-v8a", "USB", 2400, 1080, 60, 400, new[] { "c2.avc" }), FrameFlags.None, crypto));
        await handshaked.Task.WaitAsync(TimeSpan.FromSeconds(5));

        fx.Server.SendDisconnectAndFlush("HOST_APP_CLOSED", 300);

        bool gotHostClosed = false;
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && !gotHostClosed)
        {
            var f = await ProtocolCodec.ReadFrameAsync(stream, sid, CancellationToken.None, crypto);
            if (f?.Type == MessageType.Disconnect)
            {
                var msg = ProtocolCodec.DecodeJson<DisconnectMessage>(f.Payload);
                gotHostClosed = msg.Reason == "HOST_APP_CLOSED";
            }
        }
        Assert.True(gotHostClosed);
    }
}

public sealed class MediaFoundationEncoderSmokeTests
{
    [Fact]
    public void H264Encoder_EncodesSynthetic720pNv12Frames_ToAnnexB()
    {
        using var logger = new OfflineLogger(Path.Combine(Path.GetTempPath(), $"dooscreen-enc-{Guid.NewGuid():N}"));
        using var encoder = new MediaFoundationH264Encoder(logger);
        encoder.Initialize(1280, 720, 30, 4_500_000);

        byte[] nv12 = new byte[1280 * 720 * 3 / 2];
        EncodedVideoPacket? gotPacket = null;
        for (int i = 0; i < 20; i++)
        {
            // Fill moving luma gradient so encoder cannot drop identical static frames.
            Array.Fill(nv12, (byte)(40 + (i * 20) % 180), 0, 1280 * 720);
            Array.Fill(nv12, (byte)128, 1280 * 720, 1280 * 720 / 2);
            var pkt = encoder.EncodeNv12Frame(nv12, i * 33_333L);
            if (pkt is not null)
            {
                gotPacket = pkt;
                break;
            }
        }

        Assert.NotNull(gotPacket);
        Assert.True(gotPacket!.AnnexBData.Length > 16);
        Assert.True(gotPacket.IsKeyframe || gotPacket.HasCodecConfig);
        Assert.False(string.IsNullOrWhiteSpace(encoder.EncoderName));
    }
}

public sealed class DeviceProfileCalculatorTests
{
    [Fact]
    public void AutoCalibrates_SmartphoneAndTablet_WithEvenAspectMatchedDimensions()
    {
        var phone = new ConnectedClientInfo("iQOO Z10x", "vivo", "I2404", "16", "arm64-v8a", "USB", 2408, 1080, 120, 400, new[] { "c2.mtk.avc.decoder" });
        var recPhone = DeviceProfileCalculator.BuildRecommendation(phone, DisplayZoomPreset.Auto, hasHardwareEncoder: true);
        Assert.Equal("Smartphone", recPhone.DeviceCategory);
        Assert.Equal(DisplayZoomPreset.ExtraLarge, recPhone.RecommendedZoom);
        Assert.Equal(0, recPhone.TargetWidth % 2);
        Assert.Equal(0, recPhone.TargetHeight % 2);
        Assert.InRange(recPhone.TargetWidth, 1060, 1080);

        var superLarge = DeviceProfileCalculator.BuildRecommendation(phone, DisplayZoomPreset.SuperLarge, hasHardwareEncoder: true);
        Assert.InRange(superLarge.TargetWidth, 956, 970);
        Assert.InRange(superLarge.TargetHeight, 428, 436);

        var tablet = new ConnectedClientInfo("Tab", "Samsung", "SM-X810", "15", "arm64-v8a", "USB", 2560, 1600, 120, 240, new[] { "c2.qti.avc.decoder" });
        var recTab = DeviceProfileCalculator.BuildRecommendation(tablet, DisplayZoomPreset.Auto, hasHardwareEncoder: true);
        Assert.Equal("Tablet", recTab.DeviceCategory);
        Assert.Equal(DisplayZoomPreset.NativeSharp, recTab.RecommendedZoom);
    }
}
