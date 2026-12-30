using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using DooScreen.Core.Models;
using DooScreen.Core.Protocol;
using DooScreen.Core.Services;

namespace DooScreen.Usb;

public sealed record TransportMetrics(
    long FramesSent,
    long FramesDropped,
    double ThroughputMbps,
    double? RoundTripLatencyMs,
    int QueueDepth);

/// <summary>
/// Loopback-only (127.0.0.1) DSTP/1 session server intended strictly for ADB USB reverse tunneling.
/// Never binds 0.0.0.0 or any LAN/Wi-Fi adapter. Drops stale video frames under backpressure.
/// </summary>
public sealed class LoopbackSessionServer : IDisposable
{
    private readonly OfflineLogger _logger;
    private readonly PairingStore _pairingStore;
    private readonly int _port;
    private readonly int _videoQueueCapacity;

    private TcpListener? _listener;
    private TcpClient? _activeClient;
    private Stream? _activeStream;
    private DstpSessionCrypto? _sessionCrypto;
    private CancellationTokenSource? _serverCts;
    private CancellationTokenSource? _sessionCts;
    private Channel<QueuedPacket>? _controlQueue;
    private Channel<QueuedPacket>? _videoQueue;
    private SemaphoreSlim? _txSignal;
    private readonly object _videoDropLock = new();
    private int _queuedVideoCount;
    private int _sessionActive;

    private uint _sessionId;
    private uint _txSequence;
    private volatile bool _isAuthenticated;
    private volatile bool _localPairApproved;
    private volatile bool _remotePairApproved;
    private TaskCompletionSource<bool>? _disconnectFlushedTcs;
    private string _pendingPeerId = string.Empty;
    private string _pendingPeerLabel = string.Empty;
    private long _framesSent;
    private long _framesDropped;
    private long _bytesSentInWindow;
    private long _windowStartTicks;
    private double _lastThroughputMbps;
    private double? _lastRttMs;
    private long _lastPongTicks;
    private bool _disposed;

    public bool IsClientConnected => _activeStream is not null && _sessionId != 0 && _isAuthenticated;
    public bool HasActiveTransport => Volatile.Read(ref _sessionActive) != 0;
    public bool IsPairingPending => _activeStream is not null && _sessionCrypto is not null && !_isAuthenticated && !string.IsNullOrEmpty(_pendingPeerId);
    public int PairedDeviceCount => _pairingStore.PeerCount;
    public bool AllowAutoDialUsbTether { get; set; } = true;
    public string ActiveTransportLabel { get; private set; } = "USB";
    public uint ActiveSessionId => _sessionId;
    public int VideoQueueCapacity => _videoQueueCapacity;

    public event Action<ConnectedClientInfo>? ClientHandshaked;
    public event Action<InputEventMessage>? InputEventReceived;
    public event Action<string>? ClientDisconnected;
    public event Action<string>? RequestStartDisplay;
    public event Action<string>? RequestStopDisplay;
    public event Action? RequestKeyframeReceived;
    public event Action? VideoFrameDropped;
    public event Action<string, string>? PairingRequired; // (peerLabel, sasCode)
    public event Action? PairingResolved;

    private readonly record struct QueuedPacket(
        MessageType Type,
        FrameFlags Flags,
        uint SequenceNumber,
        long TimestampUs,
        byte[] PlainPayload,
        int PayloadLength,
        bool IsPooled,
        bool IsVideo,
        bool IsKeyframeOrConfig);

    public LoopbackSessionServer(OfflineLogger logger, int loopbackPort = ProtocolConstants.DefaultLoopbackPort, int videoQueueCapacity = 4, PairingStore? pairingStore = null)
    {
        _logger = logger;
        _pairingStore = pairingStore ?? new PairingStore(logger);
        _port = loopbackPort;
        _videoQueueCapacity = Math.Clamp(videoQueueCapacity, 2, 16);
    }

    public void ApprovePendingPairing()
    {
        if (!IsPairingPending) return;
        _localPairApproved = true;
        _ = EnqueueControlAsync(MessageType.PairConfirm, new PairConfirmMessage(true));
        TryCompletePairingCommit();
    }

    public void RejectPendingPairing()
    {
        if (!IsPairingPending) return;
        _ = EnqueueControlAsync(MessageType.PairConfirm, new PairConfirmMessage(false));
        CloseActiveSession("Pairing rejected by user.");
    }

    public void ForgetAllPairedDevices()
    {
        _pairingStore.ClearAllPeers();
        if (_activeStream is not null)
            CloseActiveSession("Paired devices cleared by user.");
    }

    private void TryCompletePairingCommit()
    {
        if (!_localPairApproved || !_remotePairApproved || _isAuthenticated || _sessionCrypto is null || string.IsNullOrEmpty(_pendingPeerId))
            return;

        byte[] newKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            _pairingStore.SavePeerKey(_pendingPeerId, _pendingPeerLabel, newKey);
            _ = EnqueueControlAsync(MessageType.PairCommit, new PairCommitMessage(Convert.ToBase64String(newKey)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(newKey);
        }
        MarkSessionAuthenticated("USB-ENCRYPTED-PAIRED");
    }

    private void MarkSessionAuthenticated(string authMethod)
    {
        if (_isAuthenticated) return;
        _isAuthenticated = true;
        PairingResolved?.Invoke();
        _ = EnqueueControlAsync(MessageType.AuthStatus, new AuthStatusMessage(true, authMethod, "Encrypted DSTP/2 (ECDH P-256 + AES-256-GCM)."));
        _ = EnqueueControlAsync(MessageType.Capabilities, new CapabilitiesMessage(2408, 1080, 60, new[] { "video/avc" }, false, false, true));
        _logger.Info("Security", $"Encrypted DSTP/2 session authenticated ({authMethod}).");
    }

    public void Start()
    {
        if (_listener is not null || _disposed) return;

        // STRICT SECURITY BOUNDARY: loopback IPv4 (127.0.0.1) ONLY.
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Server.NoDelay = true;
        _listener.Start(backlog: 1);

        _serverCts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoopAsync(_serverCts.Token));
        _ = Task.Run(() => AoaAccessoryPollLoopAsync(_serverCts.Token));
        _ = Task.Run(() => UsbTetherDialLoopAsync(_serverCts.Token));
        _logger.Info("Transport", $"DSTP/2 encrypted USB server ready: AOA 2.0 (WinUSB) + loopback 127.0.0.1:{_port} + USB RNDIS tethering (zero Wi-Fi/LAN).");
    }

    private async Task AoaAccessoryPollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!HasActiveTransport && AllowAutoDialUsbTether)
                {
                    var aoaStream = AoaWinUsbTransport.TryOpenOrSwitchToAoa(_logger, out bool switched);
                    if (aoaStream is not null)
                    {
                        ActiveTransportLabel = "USB AOA 2.0 (Plug & Play, No Developer Mode)";
                        await HandleSessionStreamAsync(aoaStream, null, "USB-AOA", "Physical USB AOA 2.0 accessory stream.", ct).ConfigureAwait(false);
                    }
                    else if (switched)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(900), ct).ConfigureAwait(false);
                        continue;
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.Debug("AOA", $"AOA poll note: {ex.Message}");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(6.0), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<bool> TryDialUsbTetherNowAsync(CancellationToken ct = default)
    {
        if (HasActiveTransport || _disposed) return IsClientConnected;
        var link = UsbTetherDetector.FindActiveUsbTetherLink(_logger);
        if (link is null) return false;
        return await ConnectToUsbTetherAsync(link, ct).ConfigureAwait(false);
    }

    private async Task UsbTetherDialLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!HasActiveTransport && AllowAutoDialUsbTether)
                {
                    var link = UsbTetherDetector.FindActiveUsbTetherLink(_logger);
                    if (link is not null)
                        await ConnectToUsbTetherAsync(link, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.Debug("USB-Tether", $"Dial loop note: {ex.Message}");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(4.0), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task<bool> ConnectToUsbTetherAsync(UsbTetherLink link, CancellationToken ct)
    {
        if (!UsbTetherDetector.IsPrivateIpv4(link.LocalAddress) ||
            !UsbTetherDetector.IsPrivateIpv4(link.PhoneGatewayAddress))
            return false;

        TcpClient? client = null;
        try
        {
            // Bind outbound socket strictly to the physical USB RNDIS interface IP — never Wi-Fi/LAN.
            client = new TcpClient(new IPEndPoint(link.LocalAddress, 0))
            {
                NoDelay = true,
                SendBufferSize = 96 * 1024,
                ReceiveBufferSize = 64 * 1024
            };

            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
            await client.ConnectAsync(link.PhoneGatewayAddress, ProtocolConstants.DefaultUsbTetherPort, connectCts.Token).ConfigureAwait(false);

            if (HasActiveTransport)
            {
                client.Dispose();
                return false;
            }

            ActiveTransportLabel = "USB Tethering (No Developer Mode)";
            _logger.Info("Transport", $"Connected directly over USB Tethering ({link.AdapterName}, port {ProtocolConstants.DefaultUsbTetherPort}).");
            await HandleSessionAsync(client, "USB-TETHER", "Direct private USB tethering interface session.", ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            client?.Dispose();
            return false;
        }
        catch (SocketException)
        {
            client?.Dispose();
            return false;
        }
        catch (Exception ex)
        {
            client?.Dispose();
            _logger.Debug("USB-Tether", $"Connect attempt failed: {ex.Message}");
            return false;
        }
    }

    public void Stop()
    {
        CloseActiveSession("Host stopped transport.");
        try { _serverCts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _serverCts?.Dispose();
        _serverCts = null;
    }

    public TransportMetrics GetMetrics()
    {
        long now = Stopwatch.GetTimestamp();
        double elapsedSec = (double)(now - _windowStartTicks) / Stopwatch.Frequency;
        if (elapsedSec >= 0.5)
        {
            long bytes = Interlocked.Exchange(ref _bytesSentInWindow, 0);
            _windowStartTicks = now;
            _lastThroughputMbps = (bytes * 8.0) / (elapsedSec * 1_000_000.0);
        }

        return new TransportMetrics(
            FramesSent: Interlocked.Read(ref _framesSent),
            FramesDropped: Interlocked.Read(ref _framesDropped),
            ThroughputMbps: _lastThroughputMbps,
            RoundTripLatencyMs: _lastRttMs,
            QueueDepth: Volatile.Read(ref _queuedVideoCount));
    }

    public bool TryEnqueueVideoFrame(int width, int height, FrameFlags flags, ReadOnlySpan<byte> annexBData, long timestampUs)
    {
        var videoQueue = _videoQueue;
        if (!IsClientConnected || videoQueue is null) return false;
        if (width <= 0 || width > 8192 || height <= 0 || height > 8192) return false;

        int payloadLen = ProtocolConstants.VideoSubHeaderSizeBytes + annexBData.Length;
        if (payloadLen > ProtocolConstants.MaxVideoPayloadBytes) return false;

        bool isCritical = flags.HasFlag(FrameFlags.Keyframe) || flags.HasFlag(FrameFlags.CodecConfig);
        byte[] plain = System.Buffers.ArrayPool<byte>.Shared.Rent(payloadLen);
        var sub = plain.AsSpan(0, ProtocolConstants.VideoSubHeaderSizeBytes);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(0, 2), (ushort)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(2, 2), (ushort)height);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(sub.Slice(4, 4), (uint)flags);
        annexBData.CopyTo(plain.AsSpan(ProtocolConstants.VideoSubHeaderSizeBytes, annexBData.Length));

        var pkt = new QueuedPacket(
            MessageType.VideoFrame,
            flags,
            NextSeq(),
            timestampUs,
            plain,
            payloadLen,
            IsPooled: true,
            IsVideo: true,
            IsKeyframeOrConfig: isCritical);

        lock (_videoDropLock)
        {
            if (_queuedVideoCount >= _videoQueueCapacity)
            {
                if (!isCritical)
                {
                    // Drop stale non-keyframe immediately under backpressure (zero crypto CPU wasted!) and request IDR.
                    System.Buffers.ArrayPool<byte>.Shared.Return(plain);
                    Interlocked.Increment(ref _framesDropped);
                    VideoFrameDropped?.Invoke();
                    return false;
                }

                // Make room for IDR/SPS/PPS by discarding oldest queued video packet.
                if (videoQueue.Reader.TryRead(out var evicted))
                {
                    if (evicted.IsPooled)
                        System.Buffers.ArrayPool<byte>.Shared.Return(evicted.PlainPayload);
                    _queuedVideoCount = Math.Max(0, _queuedVideoCount - 1);
                    Interlocked.Increment(ref _framesDropped);
                }
            }

            if (videoQueue.Writer.TryWrite(pkt))
            {
                _queuedVideoCount++;
                _txSignal?.Release();
                return true;
            }
        }

        System.Buffers.ArrayPool<byte>.Shared.Return(plain);
        Interlocked.Increment(ref _framesDropped);
        return false;
    }

    public Task SendDisplayConfigAsync(DisplayConfigMessage message) =>
        EnqueueControlAsync(MessageType.DisplayConfig, message);

    public Task SendVideoConfigAsync(VideoConfigMessage message) =>
        EnqueueControlAsync(MessageType.VideoConfig, message);

    public Task SendStartDisplayAsync(StartDisplayMessage message) =>
        EnqueueControlAsync(MessageType.StartDisplay, message);

    public Task SendStopDisplayAsync(string reason) =>
        EnqueueControlAsync(MessageType.StopDisplay, new StopDisplayMessage(reason));

    public Task SendDisconnectAsync(string reason) =>
        EnqueueControlAsync(MessageType.Disconnect, new DisconnectMessage(reason));

    public void SendDisconnectAndFlush(string reason, int timeoutMs = 200)
    {
        if (!IsClientConnected || _controlQueue is null) return;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _disconnectFlushedTcs = tcs;
        _ = SendDisconnectAsync(reason);
        try { tcs.Task.Wait(Math.Clamp(timeoutMs, 25, 1000)); } catch { }
        _disconnectFlushedTcs = null;
    }

    public Task SendErrorAsync(string code, string message, bool fatal) =>
        EnqueueControlAsync(MessageType.Error, new ErrorMessage(code, message, fatal));

    private Task EnqueueControlAsync<T>(MessageType type, T payload)
    {
        var queue = _controlQueue;
        if (queue is null || _sessionId == 0) return Task.CompletedTask;
        byte[] json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload);
        var pkt = new QueuedPacket(
            type,
            FrameFlags.None,
            NextSeq(),
            ProtocolCodec.GetTimestampMicroseconds(),
            json,
            json.Length,
            IsPooled: false,
            IsVideo: false,
            IsKeyframeOrConfig: true);
        queue.Writer.TryWrite(pkt);
        _txSignal?.Release();
        return Task.CompletedTask;
    }

    private uint NextSeq() => Interlocked.Increment(ref _txSequence);

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient? client = null;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is not IPEndPoint remoteEp || !IPAddress.IsLoopback(remoteEp.Address))
                {
                    _logger.Warning("Security", "Rejected non-loopback connection attempt.");
                    client.Dispose();
                    continue;
                }

                if (Volatile.Read(ref _sessionActive) != 0 || IsClientConnected)
                {
                    _logger.Warning("Security", "Rejected concurrent loopback connection while a USB session is already active.");
                    client.Dispose();
                    continue;
                }

                ActiveTransportLabel = "USB (ADB reverse loopback)";
                client.NoDelay = true;
                client.SendBufferSize = 96 * 1024;
                client.ReceiveBufferSize = 64 * 1024;
                var acceptedClient = client;
                client = null; // Ownership transferred to session task.
                _ = Task.Run(() => HandleSessionAsync(acceptedClient, "USB-LOOPBACK", "Authorized physical USB ADB loopback tunnel.", ct));
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                client?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                client?.Dispose();
                _logger.Warning("Transport", $"Accept loop error: {ex.Message}");
            }
        }
    }

    private Task HandleSessionAsync(TcpClient client, string authMethod, string authDetail, CancellationToken serverCt) =>
        HandleSessionStreamAsync(client.GetStream(), client, authMethod, authDetail, serverCt);

    private async Task HandleSessionStreamAsync(Stream stream, TcpClient? client, string authMethod, string authDetail, CancellationToken serverCt)
    {
        if (Interlocked.CompareExchange(ref _sessionActive, 1, 0) != 0)
        {
            _logger.Warning("Security", "Rejected concurrent session attempt while another USB transport is active.");
            try { stream.Dispose(); } catch { }
            try { client?.Dispose(); } catch { }
            return;
        }

        _activeClient = client;
        _activeStream = stream;
        _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        var ct = _sessionCts.Token;

        _controlQueue = Channel.CreateBounded<QueuedPacket>(new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        _videoQueue = Channel.CreateBounded<QueuedPacket>(new BoundedChannelOptions(_videoQueueCapacity + 1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _txSignal = new SemaphoreSlim(0);

        _queuedVideoCount = 0;
        _framesSent = 0;
        _framesDropped = 0;
        _bytesSentInWindow = 0;
        _windowStartTicks = Stopwatch.GetTimestamp();
        _lastRttMs = null;
        _lastPongTicks = Stopwatch.GetTimestamp();
        _txSequence = 0;
        _isAuthenticated = false;
        _localPairApproved = false;
        _remotePairApproved = false;
        _pendingPeerId = string.Empty;
        _pendingPeerLabel = string.Empty;

        uint newSessionId = 0;
        while (newSessionId == 0)
            newSessionId = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
        _sessionId = newSessionId;

        var (eph, hostPubB64, hostNonce16) = DstpSessionCrypto.GenerateEphemeral();
        using var hostEcdhOwner = eph;

        string disconnectReason = "Session ended.";
        try
        {
            // Send host plaintext DSTP/2 HELLO with ephemeral ECDH P-256 public key + random nonce.
            await WriteRawAsync(ProtocolCodec.EncodeJson(
                MessageType.Hello,
                _sessionId,
                NextSeq(),
                ProtocolCodec.GetTimestampMicroseconds(),
                new HelloMessage(
                    ClientRole: "host",
                    AppVersion: "1.0.0",
                    ProtocolVersion: ProtocolConstants.Version,
                    Nonce: Convert.ToHexString(RandomNumberGenerator.GetBytes(8)),
                    EphemeralPubKeySpkiB64: hostPubB64,
                    RandomNonceB64: Convert.ToBase64String(hostNonce16),
                    DeviceId: _pairingStore.HostId,
                    DeviceLabel: _pairingStore.HostLabel)), ct).ConfigureAwait(false);

            var writerTask = Task.Run(() => WriterLoopAsync(ct), ct);
            var heartbeatTask = Task.Run(() => HeartbeatLoopAsync(ct), ct);
            var readerTask = Task.Run(() => ReaderLoopAsync(eph, hostPubB64, hostNonce16, authMethod, ct), ct);

            var finished = await Task.WhenAny(writerTask, heartbeatTask, readerTask).ConfigureAwait(false);
            try { _sessionCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { await Task.WhenAll(writerTask, heartbeatTask, readerTask).ConfigureAwait(false); } catch { }
            await finished.ConfigureAwait(false);
        }
        catch (DooScreen.Core.Protocol.ProtocolViolationException pex)
        {
            disconnectReason = $"Protocol violation ({pex.Code}): {pex.Message}";
            _logger.Warning("Security", disconnectReason);
        }
        catch (OperationCanceledException)
        {
            disconnectReason = "Session cancelled.";
        }
        catch (ObjectDisposedException)
        {
            disconnectReason = "Session closed.";
        }
        catch (IOException ex)
        {
            disconnectReason = $"USB transport closed: {ex.Message}";
        }
        catch (Exception ex)
        {
            disconnectReason = $"Session error: {ex.Message}";
            _logger.Error("Transport", disconnectReason, ex);
        }
        finally
        {
            CloseActiveSession(disconnectReason);
        }
    }

    private async Task WriterLoopAsync(CancellationToken ct)
    {
        var ctrlReader = _controlQueue!.Reader;
        var videoReader = _videoQueue!.Reader;
        var signal = _txSignal!;

        while (!ct.IsCancellationRequested)
        {
            bool sentAny = false;
            while (ctrlReader.TryRead(out var ctrlPkt))
            {
                await EncryptAndWritePacketAsync(ctrlPkt, ct).ConfigureAwait(false);
                sentAny = true;
            }

            if (videoReader.TryRead(out var vidPkt))
            {
                lock (_videoDropLock) { _queuedVideoCount = Math.Max(0, _queuedVideoCount - 1); }
                await EncryptAndWritePacketAsync(vidPkt, ct).ConfigureAwait(false);
                Interlocked.Increment(ref _framesSent);
                sentAny = true;
            }

            if (!sentAny)
            {
                // Instant wakeup (<0.1ms) instead of Windows 15.6ms Task.Delay(2) penalty.
                await signal.WaitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private async Task EncryptAndWritePacketAsync(QueuedPacket pkt, CancellationToken ct)
    {
        var crypto = _sessionCrypto;
        try
        {
            if (crypto is null || _sessionId == 0) return;
            // Encrypt strictly on the single writer thread right before wire send so txCounter
            // is 100% monotonic across concurrent video + control (PING/config) queues.
            byte[] wire = ProtocolCodec.EncodeFrame(
                pkt.Type,
                pkt.Flags,
                _sessionId,
                pkt.SequenceNumber,
                pkt.TimestampUs,
                pkt.PlainPayload.AsSpan(0, pkt.PayloadLength),
                crypto);
            await WriteRawAsync(wire, ct).ConfigureAwait(false);
            if (pkt.Type == MessageType.Disconnect)
                _disconnectFlushedTcs?.TrySetResult(true);
        }
        finally
        {
            if (pkt.IsPooled)
                System.Buffers.ArrayPool<byte>.Shared.Return(pkt.PlainPayload);
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(ProtocolConstants.HeartbeatInterval, ct).ConfigureAwait(false);
            if (_sessionCrypto is null) continue;
            double maxIdle = _isAuthenticated ? ProtocolConstants.HeartbeatTimeout.TotalSeconds : 90.0;
            double sincePongSec = (double)(Stopwatch.GetTimestamp() - Volatile.Read(ref _lastPongTicks)) / Stopwatch.Frequency;
            if (sincePongSec > maxIdle)
            {
                _logger.Warning("Transport", $"Heartbeat timeout after {sincePongSec:F1}s without PONG.");
                break;
            }

            long ts = ProtocolCodec.GetTimestampMicroseconds();
            await EnqueueControlAsync(MessageType.Ping, new PingPongMessage(ts)).ConfigureAwait(false);
        }
    }

    private async Task ReaderLoopAsync(
        System.Security.Cryptography.ECDiffieHellman hostEcdh,
        string hostPubB64,
        byte[] hostNonce16,
        string authMethod,
        CancellationToken ct)
    {
        var stream = _activeStream!;
        bool clientHelloSeen = false;
        byte[]? savedPeerKey = null;

        try
        {
        while (!ct.IsCancellationRequested)
        {
            var frame = await ProtocolCodec.ReadFrameAsync(stream, clientHelloSeen ? _sessionId : null, ct, _sessionCrypto).ConfigureAwait(false);
            if (frame is null)
                break;

            if (!clientHelloSeen && frame.Type is not (MessageType.Hello or MessageType.Disconnect or MessageType.Error))
                throw new DooScreen.Core.Protocol.ProtocolViolationException("EXPECTED_HELLO", $"Received {frame.Type} before HELLO handshake.");

            if (clientHelloSeen && !_isAuthenticated && frame.Type is not (MessageType.PairProof or MessageType.PairConfirm or MessageType.Ping or MessageType.Pong or MessageType.Disconnect or MessageType.Error))
                throw new DooScreen.Core.Protocol.ProtocolViolationException("PAIRING_REQUIRED", $"Received {frame.Type} before pairing authentication completed.");

            switch (frame.Type)
            {
                case MessageType.Hello:
                    if (clientHelloSeen)
                        throw new DooScreen.Core.Protocol.ProtocolViolationException("DUPLICATE_HELLO", "Unexpected duplicate HELLO.");
                    var hello = ProtocolCodec.DecodeJson<HelloMessage>(frame.Payload);
                    if (hello.ProtocolVersion != ProtocolConstants.Version)
                        throw new DooScreen.Core.Protocol.ProtocolViolationException("BAD_VERSION", $"Client protocol {hello.ProtocolVersion} unsupported.");
                    if (string.IsNullOrWhiteSpace(hello.EphemeralPubKeySpkiB64) ||
                        string.IsNullOrWhiteSpace(hello.RandomNonceB64) ||
                        string.IsNullOrWhiteSpace(hello.DeviceId))
                        throw new DooScreen.Core.Protocol.ProtocolViolationException("BAD_KEY_EXCHANGE", "Missing DSTP/2 ECDH fields in HELLO.");

                    byte[] clientNonce16;
                    try { clientNonce16 = Convert.FromBase64String(hello.RandomNonceB64); }
                    catch (FormatException) { throw new DooScreen.Core.Protocol.ProtocolViolationException("BAD_KEY_EXCHANGE", "Malformed client nonce."); }

                    _pendingPeerId = hello.DeviceId.Length > 64 ? hello.DeviceId[..64] : hello.DeviceId;
                    _pendingPeerLabel = string.IsNullOrWhiteSpace(hello.DeviceLabel) ? "Android phone" : (hello.DeviceLabel.Length > 64 ? hello.DeviceLabel[..64] : hello.DeviceLabel);

                    _sessionCrypto = DstpSessionCrypto.Derive(
                        isHost: true,
                        localEcdh: hostEcdh,
                        hostPubSpkiB64: hostPubB64,
                        clientPubSpkiB64: hello.EphemeralPubKeySpkiB64,
                        hostNonce16: hostNonce16,
                        clientNonce16: clientNonce16,
                        hostDeviceId: _pairingStore.HostId,
                        clientDeviceId: _pendingPeerId);

                    clientHelloSeen = true;
                    savedPeerKey = _pairingStore.GetPeerKey(_pendingPeerId);
                    string myProof = savedPeerKey is not null ? _sessionCrypto.ComputePairingProofHex(savedPeerKey, "host") : string.Empty;
                    _logger.Info("Security", $"Encrypted DSTP/2 tunnel established (ECDH P-256 + AES-256-GCM) with '{_pendingPeerLabel}'.");
                    await EnqueueControlAsync(MessageType.PairProof, new PairProofMessage(myProof)).ConfigureAwait(false);
                    break;

                case MessageType.PairProof:
                    var proof = ProtocolCodec.DecodeJson<PairProofMessage>(frame.Payload);
                    if (savedPeerKey is not null && _sessionCrypto!.VerifyPairingProofHex(savedPeerKey, "android", proof.ProofHex))
                    {
                        CryptographicOperations.ZeroMemory(savedPeerKey);
                        savedPeerKey = null;
                        MarkSessionAuthenticated(authMethod);
                    }
                    else
                    {
                        if (savedPeerKey is not null)
                        {
                            CryptographicOperations.ZeroMemory(savedPeerKey);
                            savedPeerKey = null;
                        }
                        _logger.Info("Security", $"Pairing confirmation required for '{_pendingPeerLabel}' (6-digit SAS match).");
                        PairingRequired?.Invoke(_pendingPeerLabel, _sessionCrypto!.SasCode);
                    }
                    break;

                case MessageType.PairConfirm:
                    var confirm = ProtocolCodec.DecodeJson<PairConfirmMessage>(frame.Payload);
                    if (!confirm.Accepted)
                    {
                        _logger.Info("Security", "Android phone rejected pairing confirmation.");
                        return;
                    }
                    _remotePairApproved = true;
                    TryCompletePairingCommit();
                    break;

                case MessageType.DeviceInfo:
                    var info = ProtocolCodec.DecodeJson<DeviceInfoMessage>(frame.Payload);
                    var connected = new ConnectedClientInfo(
                        info.DeviceName, info.Manufacturer, info.Model, info.OsVersion,
                        info.Architecture, info.UsbMode, info.ScreenWidth, info.ScreenHeight,
                        info.RefreshRateHz, info.DensityDpi, info.HardwareCodecs);
                    _logger.Info("Transport", $"Android client ready: {info.Manufacturer} {info.Model} (Android {info.OsVersion}, {info.ScreenWidth}x{info.ScreenHeight}@{info.RefreshRateHz:F0}Hz).");
                    ClientHandshaked?.Invoke(connected);
                    break;

                case MessageType.StartDisplay:
                    RequestStartDisplay?.Invoke("client");
                    break;

                case MessageType.StopDisplay:
                    RequestStopDisplay?.Invoke("client");
                    break;

                case MessageType.RequestKeyframe:
                    RequestKeyframeReceived?.Invoke();
                    break;

                case MessageType.InputEvent:
                    var input = ProtocolCodec.DecodeJson<InputEventMessage>(frame.Payload);
                    InputEventReceived?.Invoke(input);
                    break;

                case MessageType.Ping:
                    var ping = frame.Payload.Length > 0
                        ? ProtocolCodec.DecodeJson<PingPongMessage>(frame.Payload)
                        : new PingPongMessage(frame.TimestampUs);
                    await EnqueueControlAsync(MessageType.Pong, ping).ConfigureAwait(false);
                    break;

                case MessageType.Pong:
                    Volatile.Write(ref _lastPongTicks, Stopwatch.GetTimestamp());
                    if (frame.Payload.Length > 0)
                    {
                        var pong = ProtocolCodec.DecodeJson<PingPongMessage>(frame.Payload);
                        long nowUs = ProtocolCodec.GetTimestampMicroseconds();
                        if (pong.EchoTimestampUs > 0 && nowUs >= pong.EchoTimestampUs)
                            _lastRttMs = (nowUs - pong.EchoTimestampUs) / 1000.0;
                    }
                    break;

                case MessageType.Disconnect:
                    _logger.Info("Transport", "Client sent DISCONNECT.");
                    return;

                case MessageType.Error:
                    var err = ProtocolCodec.DecodeJson<ErrorMessage>(frame.Payload);
                    _logger.Warning("ClientError", $"{err.Code}: {err.Message} (fatal={err.Fatal})");
                    if (err.Fatal) return;
                    break;
            }
        }
        }
        finally
        {
            if (savedPeerKey is not null)
                CryptographicOperations.ZeroMemory(savedPeerKey);
        }
    }

    private async Task WriteRawAsync(byte[] data, CancellationToken ct)
    {
        var stream = _activeStream;
        if (stream is null) return;
        await stream.WriteAsync(data, ct).ConfigureAwait(false);
        Interlocked.Add(ref _bytesSentInWindow, data.Length);
    }

    private void CloseActiveSession(string reason)
    {
        bool hadSession = _sessionId != 0 || _activeClient is not null || _activeStream is not null;
        bool wasPairing = IsPairingPending;
        _sessionId = 0;
        _isAuthenticated = false;
        _localPairApproved = false;
        _remotePairApproved = false;
        _pendingPeerId = string.Empty;
        _pendingPeerLabel = string.Empty;
        _disconnectFlushedTcs?.TrySetResult(false);
        _disconnectFlushedTcs = null;
        Interlocked.Exchange(ref _sessionActive, 0);

        try { _sessionCts?.Cancel(); } catch { }
        try { _controlQueue?.Writer.TryComplete(); } catch { }
        try { _videoQueue?.Writer.TryComplete(); } catch { }
        try { _activeStream?.Dispose(); } catch { }
        try { _activeClient?.Dispose(); } catch { }
        try { _sessionCrypto?.Dispose(); } catch { }

        _activeStream = null;
        _activeClient = null;
        _sessionCrypto = null;
        _controlQueue = null;
        _videoQueue = null;
        _sessionCts?.Dispose();
        _sessionCts = null;
        _queuedVideoCount = 0;

        if (wasPairing)
            PairingResolved?.Invoke();

        if (hadSession)
        {
            _logger.Info("Transport", $"Closed USB session: {reason}");
            ClientDisconnected?.Invoke(reason);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
