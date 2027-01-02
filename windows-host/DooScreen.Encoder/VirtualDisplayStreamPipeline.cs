using System.Diagnostics;
using System.Runtime.InteropServices;
using DooScreen.Core.Models;
using DooScreen.Core.Protocol;
using DooScreen.Core.Services;

namespace DooScreen.Encoder;

public sealed record StreamPipelineStats(
    int Width,
    int Height,
    double CurrentFps,
    double TargetBitrateMbps,
    string EncoderName,
    bool IsHardwareEncoder,
    double LastEncodeLatencyMs,
    long FramesEncoded);

/// <summary>
/// Orchestrates DXGI virtual monitor capture -> real mouse cursor compositing ->
/// parallel unsafe BGRA-to-NV12 conversion -> Media Foundation H.264 encode (Intel QSV HW).
/// Uses 1ms Windows multimedia timer resolution while streaming for smooth 60 FPS pacing.
/// </summary>
public sealed class VirtualDisplayStreamPipeline : IDisposable
{
    private readonly OfflineLogger _logger;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private DxgiVirtualMonitorCapture? _capture;
    private MediaFoundationH264Encoder? _encoder;
    private AdaptiveQualityController? _adaptive;

    private string _encoderName = "Unavailable";
    private bool _isHardware;
    private int _width;
    private int _height;
    private double _lastEncodeMs;
    private double _currentFps;
    private long _framesEncoded;
    private bool _disposed;
    private volatile CursorMode _cursorMode = CursorMode.Normal;

    public CursorMode CursorMode
    {
        get => _cursorMode;
        set => _cursorMode = value;
    }

    public bool IsRunning => _worker is { IsCompleted: false };
    public string EncoderName => _encoderName;
    public bool IsHardwareEncoder => _isHardware;

    public event Action<EncodedVideoPacket>? FrameEncoded;
    public event Action<string>? PipelineFaulted;

    public VirtualDisplayStreamPipeline(OfflineLogger logger) => _logger = logger;

    public StreamPipelineStats GetStats() => new(
        Width: _width,
        Height: _height,
        CurrentFps: _currentFps,
        TargetBitrateMbps: (_adaptive?.CurrentBitrateBps ?? 0) / 1_000_000.0,
        EncoderName: _encoderName,
        IsHardwareEncoder: _isHardware,
        LastEncodeLatencyMs: _lastEncodeMs,
        FramesEncoded: Interlocked.Read(ref _framesEncoded));

    public void RequestKeyframe(bool immediate = false) => _encoder?.RequestKeyframe(immediate);

    public void UpdateMonitorOrigin(int left, int top) => _capture?.UpdateMonitorOrigin(left, top);

    public void Start(
        MonitorDescriptor virtualMonitor,
        QualityPreset preset,
        Func<(int QueueDepth, int QueueCapacity, double DropRate)> queueMetricsProvider)
    {
        if (virtualMonitor.IsPrimary || !virtualMonitor.IsVirtualAdapter)
            throw new InvalidOperationException("Anti-mirror invariant: refusing to stream primary or non-virtual display.");

        Stop();

        _width = Math.Clamp(preset.TargetWidth, 640, 3840);
        _height = Math.Clamp(preset.TargetHeight, 360, 2160);
        _width -= _width % 2;
        _height -= _height % 2;
        _adaptive = new AdaptiveQualityController(preset);
        _framesEncoded = 0;
        _currentFps = 0;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _worker = Task.Run(() => RunLoopAsync(virtualMonitor, preset, queueMetricsProvider, ct), ct);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _worker?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _worker = null;
        _cts?.Dispose();
        _cts = null;

        bool hadResources = _encoder is not null || _capture is not null;
        _encoder?.Dispose();
        _encoder = null;
        _capture?.Dispose();
        _capture = null;
        _currentFps = 0;
        _lastEncodeMs = 0;
        if (hadResources)
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
    }

    private void RunLoopAsync(
        MonitorDescriptor virtualMonitor,
        QualityPreset preset,
        Func<(int QueueDepth, int QueueCapacity, double DropRate)> queueMetricsProvider,
        CancellationToken ct)
    {
        bool timerRaised = false;
        try
        {
            timerRaised = timeBeginPeriod(1) == 0;

            _capture = new DxgiVirtualMonitorCapture(_logger);
            _capture.Initialize(virtualMonitor);

            _encoder = new MediaFoundationH264Encoder(_logger);
            _encoder.Initialize(_width, _height, preset.TargetFps, _adaptive!.CurrentBitrateBps);
            _encoderName = _encoder.EncoderName;
            _isHardware = _encoder.IsHardwareAccelerated;

            byte[] desktopBgra = new byte[_capture.Width * _capture.Height * 4];
            byte[]? compositeBgra = null;
            byte[] nv12Buffer = new byte[_width * _height * 3 / 2];

            long fpsWindowStart = Stopwatch.GetTimestamp();
            long framesInWindow = 0;
            long lastAdaptTick = Stopwatch.GetTimestamp();
            long lastSendTick = Stopwatch.GetTimestamp();
            long lastActivityTick = Stopwatch.GetTimestamp();
            long nextFrameDueTick = Stopwatch.GetTimestamp();
            bool hasCapturedOnce = false;
            int warmupFramesRemaining = 10;
            bool isIdleEco = false;
            CursorMode lastCursorMode = _cursorMode;

            int lastCurX = int.MinValue;
            int lastCurY = int.MinValue;
            IntPtr lastCurHandle = IntPtr.Zero;
            bool lastCurInside = false;

            while (!ct.IsCancellationRequested)
            {
                int targetFps = Math.Max(15, _adaptive.CurrentFps);
                double frameIntervalMs = 1000.0 / targetFps;
                long frameIntervalTicks = (long)(Stopwatch.Frequency / (double)targetFps);

                bool gotDesktopFrame;
                long acquireStartTick = Stopwatch.GetTimestamp();
                try
                {
                    // DXGI AcquireNextFrame blocks efficiently in the kernel (0% CPU) and wakes instantly
                    // on desktop changes — avoid stacking sleeps on top of it.
                    int waitTimeoutMs = isIdleEco ? 33 : (int)Math.Clamp(frameIntervalMs * 0.5, 4, 16);
                    gotDesktopFrame = _capture.TryAcquireBgraFrame(waitTimeoutMs, desktopBgra, out int srcW, out int srcH);
                    if (gotDesktopFrame)
                    {
                        hasCapturedOnce = true;
                    }
                }
                catch (InvalidOperationException lostEx) when (!ct.IsCancellationRequested)
                {
                    _logger.Warning("Capture", $"{lostEx.Message} Attempting recovery...");
                    Thread.Sleep(250);
                    _capture.Initialize(virtualMonitor);
                    desktopBgra = new byte[_capture.Width * _capture.Height * 4];
                    compositeBgra = null;
                    _encoder.RequestKeyframe(immediate: true);
                    nextFrameDueTick = Stopwatch.GetTimestamp();
                    continue;
                }

                // Check real Windows mouse cursor state — triggers instant 60 FPS cursor redraw on static screens!
                bool hasCursor = _capture.TryGetCursorState(out int curX, out int curY, out IntPtr curHandle, out bool curInside);
                bool cursorChanged =
                    curInside != lastCurInside ||
                    (curInside && (curX != lastCurX || curY != lastCurY || curHandle != lastCurHandle));

                long checkTick = Stopwatch.GetTimestamp();
                if (gotDesktopFrame || (hasCapturedOnce && cursorChanged))
                {
                    lastActivityTick = checkTick;
                }

                double idleForMs = (double)(checkTick - lastActivityTick) * 1000.0 / Stopwatch.Frequency;
                bool enterEco = hasCapturedOnce && warmupFramesRemaining == 0 && idleForMs >= 1000.0;
                if (enterEco != isIdleEco)
                {
                    isIdleEco = enterEco;
                    if (isIdleEco && timerRaised)
                    {
                        // Release 1ms system timer during static screen to save laptop battery & CPU.
                        timeEndPeriod(1);
                        timerRaised = false;
                    }
                    else if (!isIdleEco && !timerRaised)
                    {
                        timerRaised = timeBeginPeriod(1) == 0;
                        nextFrameDueTick = checkTick; // Re-anchor deadline smoothly on wake from eco idle.
                    }
                }

                double sinceLastSendMs = (double)(checkTick - lastSendTick) * 1000.0 / Stopwatch.Frequency;
                bool sendKeepalive = hasCapturedOnce && (warmupFramesRemaining > 0 || sinceLastSendMs >= (isIdleEco ? 1000.0 : 250.0));

                CursorMode activeCursorMode = _cursorMode;
                bool cursorModeChanged = activeCursorMode != lastCursorMode;
                lastCursorMode = activeCursorMode;

                if (!gotDesktopFrame && !(hasCapturedOnce && (cursorChanged || cursorModeChanged)) && !sendKeepalive)
                {
                    double waitedMs = (double)(checkTick - acquireStartTick) * 1000.0 / Stopwatch.Frequency;
                    if (waitedMs < 4.0)
                        Thread.Sleep(isIdleEco ? 8 : 1);
                    continue;
                }

                lastCurX = curX;
                lastCurY = curY;
                lastCurHandle = curHandle;
                lastCurInside = curInside;

                byte[] frameToConvert = desktopBgra;
                if (hasCursor && curInside)
                {
                    compositeBgra ??= new byte[_capture.Width * _capture.Height * 4];
                    Buffer.BlockCopy(desktopBgra, 0, compositeBgra, 0, desktopBgra.Length);
                    _capture.CompositeCursorOntoBgra(compositeBgra, _capture.Width, _capture.Height, curHandle, curX, curY, activeCursorMode);
                    frameToConvert = compositeBgra;
                }

                DxgiVirtualMonitorCapture.ConvertBgraToNv12(frameToConvert, _capture.Width, _capture.Height, nv12Buffer, _width, _height);

                if (warmupFramesRemaining > 0)
                {
                    warmupFramesRemaining--;
                    if (warmupFramesRemaining == 5)
                        _encoder.RequestKeyframe(immediate: true);
                }

                var packet = _encoder.EncodeNv12Frame(nv12Buffer, ProtocolCodec.GetTimestampMicroseconds());
                if (packet is not null)
                {
                    lastSendTick = Stopwatch.GetTimestamp();
                    _lastEncodeMs = packet.EncodeLatencyMs;
                    long count = Interlocked.Increment(ref _framesEncoded);
                    framesInWindow++;
                    if (count == 1 || count % 120 == 0)
                    {
                        _logger.Info("Pipeline", $"Encoded frame #{count}: {packet.AnnexBData.Length}B (Key={packet.IsKeyframe}, Cfg={packet.HasCodecConfig}, {packet.EncodeLatencyMs:F1}ms, {_currentFps:F1} fps, cursor={(curInside ? $"{curX},{curY}" : "off")}).");
                    }
                    FrameEncoded?.Invoke(packet);
                }

                long now = Stopwatch.GetTimestamp();
                double windowSec = (double)(now - fpsWindowStart) / Stopwatch.Frequency;
                if (windowSec >= 1.0)
                {
                    _currentFps = framesInWindow / windowSec;
                    framesInWindow = 0;
                    fpsWindowStart = now;
                }

                if (preset.Profile == QualityProfile.Auto &&
                    (double)(now - lastAdaptTick) / Stopwatch.Frequency >= 1.5)
                {
                    lastAdaptTick = now;
                    var (depth, cap, dropRate) = queueMetricsProvider();
                    _adaptive.Update(depth, cap, dropRate, _lastEncodeMs);
                    _encoder.UpdateBitrate(_adaptive.CurrentBitrateBps);
                    if (_adaptive.RequestKeyframe)
                        _encoder.RequestKeyframe();
                }

                // Drift-free deadline pacing (zero busy-spin CPU, smooth 16.67ms cadence on 60Hz displays).
                nextFrameDueTick += frameIntervalTicks;
                if (now > nextFrameDueTick + frameIntervalTicks)
                    nextFrameDueTick = now + frameIntervalTicks;
                double remainingMs = (double)(nextFrameDueTick - now) * 1000.0 / Stopwatch.Frequency;
                if (remainingMs >= 1.5)
                    Thread.Sleep((int)Math.Floor(remainingMs));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.Error("Pipeline", "Virtual display streaming pipeline faulted", ex);
            PipelineFaulted?.Invoke(ex.Message);
        }
        finally
        {
            if (timerRaised) timeEndPeriod(1);
            _encoder?.Dispose();
            _encoder = null;
            _capture?.Dispose();
            _capture = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);
}
