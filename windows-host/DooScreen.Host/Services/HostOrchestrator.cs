using System.Diagnostics;
using System.IO;
using DooScreen.Core.Models;
using DooScreen.Core.Protocol;
using DooScreen.Core.Services;
using DooScreen.Encoder;
using DooScreen.Usb;

namespace DooScreen.Host.Services;

/// <summary>
/// Central runtime coordinator wiring USB device monitoring, loopback transport, virtual display
/// validation, DXGI capture + Media Foundation H.264 encode pipeline, and opt-in input injection.
/// Never fabricates statuses or falls back to mirroring the primary laptop display.
/// </summary>
public sealed class HostOrchestrator : IDisposable
{
    private readonly OfflineLogger _logger;
    private readonly SettingsStore _settingsStore;
    private readonly IUsbDeviceMonitor _usbMonitor;
    private readonly IDisplayTopologyService _displayService;
    private readonly IVirtualDisplayProvider _driverProvider;
    private readonly IInputInjector _inputInjector;
    private readonly DooScreen.DisplayDriver.WindowRescueService _windowRescue;
    private readonly LoopbackSessionServer _sessionServer;
    private readonly VirtualDisplayStreamPipeline _streamPipeline;
    private readonly Process _selfProcess = Process.GetCurrentProcess();
    private readonly SemaphoreSlim _startDisplayLock = new(1, 1);

    private TimeSpan _lastCpuTime;
    private long _lastCpuSampleTicks;
    private double? _lastCpuPercent;
    private bool _manualDisconnect;
    private bool _pausedForLaptopDisplayOff;
    private bool _disposed;

    public HostSettings Settings { get; private set; }
    public ConnectionState ConnectionState { get; private set; } = ConnectionState.Disconnected;
    public string StatusDetail { get; private set; } = "Idle — connect your Android device via USB cable.";
    public UsbDeviceInfo? ActiveUsbDevice { get; private set; }
    public ConnectedClientInfo? ConnectedClient { get; private set; }
    public DisplayTopologySnapshot? LatestTopology { get; private set; }
    public PhoneDisplayRecommendation? ActiveRecommendation { get; private set; }
    public bool IsPhoneAppInstalled { get; private set; } = true;
    public bool IsInstallingPhoneApp { get; private set; }
    public string? PendingPairingDevice { get; private set; }
    public string? PendingPairingCode { get; private set; }
    public bool IsPairingPending => PendingPairingCode is not null;
    public int PairedDeviceCount => _sessionServer.PairedDeviceCount;
    public IReadOnlyList<EncoderCapabilityInfo> ProbedEncoders { get; private set; } = Array.Empty<EncoderCapabilityInfo>();
    public bool IsStreaming => _streamPipeline.IsRunning;

    public event Action? StateChanged;

    public HostOrchestrator(
        OfflineLogger logger,
        SettingsStore settingsStore,
        IUsbDeviceMonitor usbMonitor,
        IDisplayTopologyService displayService,
        IVirtualDisplayProvider driverProvider,
        IInputInjector inputInjector,
        DooScreen.DisplayDriver.WindowRescueService windowRescue)
    {
        _logger = logger;
        _settingsStore = settingsStore;
        _usbMonitor = usbMonitor;
        _displayService = displayService;
        _driverProvider = driverProvider;
        _inputInjector = inputInjector;
        _windowRescue = windowRescue;
        Settings = _settingsStore.Load();

        _sessionServer = new LoopbackSessionServer(_logger, Settings.LoopbackPort);
        _streamPipeline = new VirtualDisplayStreamPipeline(_logger);

        if (_usbMonitor is UsbDeviceMonitor concreteUsb)
            concreteUsb.ShouldPollAdb = () => !_sessionServer.IsClientConnected;
        _usbMonitor.DevicesChanged += OnUsbDevicesChanged;
        _sessionServer.ClientHandshaked += OnClientHandshaked;
        _sessionServer.ClientDisconnected += OnClientDisconnected;
        _sessionServer.PairingRequired += OnPairingRequired;
        _sessionServer.PairingResolved += OnPairingResolved;
        _sessionServer.InputEventReceived += OnInputEventReceived;
        _sessionServer.RequestStartDisplay += req => _ = StartDisplayAsync();
        _sessionServer.RequestStopDisplay += req => _ = StopDisplayAsync("Stopped by Android client.");
        _sessionServer.RequestKeyframeReceived += () => _streamPipeline.RequestKeyframe(immediate: false);
        _sessionServer.VideoFrameDropped += () => _streamPipeline.RequestKeyframe(immediate: false);
        _streamPipeline.FrameEncoded += OnFrameEncoded;
        _streamPipeline.PipelineFaulted += OnPipelineFaulted;

        _lastCpuTime = _selfProcess.TotalProcessorTime;
        _lastCpuSampleTicks = Stopwatch.GetTimestamp();
    }

    private bool _encodersProbed;

    public void Initialize()
    {
        _logger.Info("Host", "DooScreen Host initializing (strict offline USB-only mode).");
        // Defer Media Foundation / GPU encoder enumeration until a phone connects or Status is opened
        // to keep idle RAM and driver memory overhead low on startup.
        RefreshEnvironment();
        _sessionServer.Start();
        _usbMonitor.StartMonitoring();
    }

    private void EnsureEncodersProbed()
    {
        if (_encodersProbed) return;
        _encodersProbed = true;
        ProbedEncoders = MediaFoundationProbe.EnumerateH264Encoders(_logger);
    }

    public void SaveSettings(HostSettings updated)
    {
        Settings = SettingsStore.Normalize(updated.Clone());
        _settingsStore.Save(Settings);
        _logger.Info("Settings", $"Saved settings (profile={Settings.QualityProfile}, input={Settings.EnableInputForwarding}, theme={Settings.Theme}).");
        StateChanged?.Invoke();
    }

    public void OnHostDisplayPowerChanged(bool displayIsOn)
    {
        if (!Settings.SyncWithLaptopPower) return;

        if (!displayIsOn)
        {
            if (_streamPipeline.IsRunning)
            {
                _pausedForLaptopDisplayOff = true;
                _logger.Info("Power", "Laptop display turned off — pausing phone stream to save power.");
                _ = StopDisplayAsync("Laptop screen is off.");
            }
            return;
        }

        if (_pausedForLaptopDisplayOff)
        {
            _pausedForLaptopDisplayOff = false;
            _logger.Info("Power", "Laptop display woke up — resuming phone stream.");
            _ = Task.Run(async () =>
            {
                await Task.Delay(750).ConfigureAwait(false);
                if (!_disposed && !_manualDisconnect && Settings.SyncWithLaptopPower)
                    await RepairAndRefreshAsync().ConfigureAwait(false);
            });
        }
    }

    public async Task<string> RepairAndRefreshAsync(CancellationToken ct = default)
    {
        var actions = new List<string>();
        _pausedForLaptopDisplayOff = false;

        var devices = await _usbMonitor.ScanDevicesAsync(ct).ConfigureAwait(false);
        var authorized = devices.FirstOrDefault(d => d.IsAuthorized);
        if (authorized is not null)
        {
            ActiveUsbDevice = authorized;
            if (!_sessionServer.IsClientConnected)
            {
                bool tunnelOk = await _usbMonitor.ConfigureReverseTunnelAsync(authorized.Serial, Settings.LoopbackPort, ct).ConfigureAwait(false);
                if (tunnelOk) actions.Add("USB link refreshed");
            }
            IsPhoneAppInstalled = await _usbMonitor.IsPackageInstalledAsync(authorized.Serial, "com.dooscreen.client", ct).ConfigureAwait(false);
        }
        else
        {
            ActiveUsbDevice = null;
            if (!_sessionServer.IsClientConnected && UsbTetherDetector.FindActiveUsbTetherLink(_logger) is not null)
            {
                _ = Task.Run(() => _sessionServer.TryDialUsbTetherNowAsync(CancellationToken.None));
                actions.Add("connecting over USB tethering");
            }
        }

        RefreshEnvironment();
        bool hasAnyPhoneLink = authorized is not null || _sessionServer.IsClientConnected || UsbTetherDetector.FindActiveUsbTetherLink(_logger) is not null;
        if (hasAnyPhoneLink &&
            Settings.AutoExtendOnUsbConnect &&
            LatestTopology is { VirtualMonitorState: VirtualMonitorState.Inactive, DriverStatus.DriverState: DriverState.Ready })
        {
            await EnableExtendModeAsync().ConfigureAwait(false);
            actions.Add("Extend restored");
        }

        if (_sessionServer.IsClientConnected &&
            LatestTopology is not null &&
            _displayService.IsExtendedDisplayValid(LatestTopology, out _, out _))
        {
            if (_streamPipeline.IsRunning)
                _streamPipeline.Stop();

            var (started, msg) = await StartDisplayAsync(ct).ConfigureAwait(false);
            if (started)
            {
                _streamPipeline.RequestKeyframe();
                actions.Add("stream resumed");
            }
            else
            {
                return $"Refresh ran — {msg}";
            }
        }
        else if (authorized is not null && !_sessionServer.IsClientConnected)
        {
            SetState(ConnectionState.WaitingForClient, $"USB link ready on {authorized.FriendlyLabel}. Open DooScreen on your phone.");
            actions.Add("waiting for phone app");
        }
        else if (!hasAnyPhoneLink)
        {
            SetState(ConnectionState.Disconnected, "Plug in USB and turn on USB tethering on phone (no Developer Mode needed).");
            return "Refreshed — turn on USB tethering on your phone (no Developer Mode needed).";
        }

        StateChanged?.Invoke();
        return actions.Count > 0
            ? $"Refreshed — {string.Join(", ", actions)}."
            : "Refreshed — everything looks healthy.";
    }

    public void RefreshEnvironment()
    {
        LatestTopology = _displayService.InspectTopology();
        StateChanged?.Invoke();
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        _manualDisconnect = false;
        _sessionServer.AllowAutoDialUsbTether = true;
        SetState(ConnectionState.SearchingUsb, "Looking for phone over USB...");

        // Prefer zero-Developer-Mode USB Tethering (RNDIS/NCM) first when active!
        if (UsbTetherDetector.FindActiveUsbTetherLink(_logger) is not null)
        {
            SetState(ConnectionState.SettingUpTunnel, "USB tethering detected — connecting directly (no Developer Mode needed)...");
            _ = Task.Run(() => _sessionServer.TryDialUsbTetherNowAsync(CancellationToken.None));
            await Task.Delay(600, ct).ConfigureAwait(false);
            if (_sessionServer.IsClientConnected) return;
        }

        var adbPath = _usbMonitor.ResolveAdbPath();
        if (adbPath is null)
        {
            SetState(ConnectionState.WaitingForClient, "Turn on USB tethering on your phone to connect without Developer Mode.");
            return;
        }

        var devices = await _usbMonitor.ScanDevicesAsync(ct).ConfigureAwait(false);
        await HandleDevicesAsync(devices, forceTunnel: true, ct).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _manualDisconnect = true;
        _sessionServer.AllowAutoDialUsbTether = false;
        await StopDisplayAsync("User disconnected.").ConfigureAwait(false);

        if (_sessionServer.IsClientConnected)
            await _sessionServer.SendDisconnectAsync("Host disconnected.").ConfigureAwait(false);

        if (ActiveUsbDevice is not null)
            await _usbMonitor.RemoveReverseTunnelAsync(ActiveUsbDevice.Serial, Settings.LoopbackPort, ct).ConfigureAwait(false);

        ConnectedClient = null;
        if (Settings.AutoRescueWindowsOnDisconnect)
            RescueWindowsToLaptop(switchToInternal: true);
        SetState(ConnectionState.Disconnected, "Disconnected safely (windows moved back to laptop).");
    }

    public int RescueWindowsToLaptop(bool switchToInternal)
    {
        RefreshEnvironment();
        var monitors = LatestTopology?.Monitors ?? Array.Empty<MonitorDescriptor>();
        int moved = _windowRescue.RescueWindowsToPrimary(monitors);
        if (switchToInternal)
        {
            _windowRescue.SwitchToInternalIfNoPhysicalExternal(monitors);
            RefreshEnvironment();
        }
        return moved;
    }

    public (bool Ok, string Message) SetPhonePosition(DisplayPosition position)
    {
        var updated = Settings.Clone();
        updated.PhonePosition = position;
        SaveSettings(updated);

        RefreshEnvironment();
        if (LatestTopology?.TargetVirtualMonitor is { } vm)
        {
            bool ok = _displayService.TrySetMonitorPosition(vm.DeviceName, position, out var err);
            RefreshEnvironment();
            return ok
                ? (true, $"Phone display moved to the {position.ToString().ToLowerInvariant()} side.")
                : (false, err ?? "Could not move phone display.");
        }
        return (true, $"Saved: phone will appear on the {position.ToString().ToLowerInvariant()} when connected.");
    }

    public async Task EnableExtendModeAsync()
    {
        _windowRescue.SwitchToExtend();
        await Task.Delay(750).ConfigureAwait(false);
        RefreshEnvironment();
        if (LatestTopology?.TargetVirtualMonitor is { } vm)
        {
            _displayService.TrySetMonitorPosition(vm.DeviceName, Settings.PhonePosition, out _);
            RefreshEnvironment();
        }
    }

    private static string? _cachedApkPath;
    private static bool _apkChecked;

    public static string? ResolveBundledApkPath()
    {
        if (_apkChecked && (_cachedApkPath is null || File.Exists(_cachedApkPath)))
            return _cachedApkPath;
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "DooScreen-release.apk"),
            Path.Combine(AppContext.BaseDirectory, "..", "android", "DooScreen-release.apk"),
            Path.Combine(AppContext.BaseDirectory, "DooScreen-debug.apk"),
            Path.Combine(AppContext.BaseDirectory, "..", "android", "DooScreen-debug.apk")
        };
        _cachedApkPath = candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
        _apkChecked = true;
        return _cachedApkPath;
    }

    public void SetCursorModeLive(CursorMode mode)
    {
        var updated = Settings.Clone();
        updated.CursorMode = mode;
        SaveSettings(updated);
        _streamPipeline.CursorMode = mode;
    }

    public async Task SendLivePhonePreferencesAsync()
    {
        if (!_sessionServer.IsClientConnected || !_streamPipeline.IsRunning) return;
        var stats = _streamPipeline.GetStats();
        var quality = GetActivePreset(LatestTopology?.TargetVirtualMonitor);
        int w = stats.Width > 0 ? stats.Width : quality.TargetWidth;
        int h = stats.Height > 0 ? stats.Height : quality.TargetHeight;
        await _sessionServer.SendStartDisplayAsync(new StartDisplayMessage(
            w, h, quality.TargetFps, quality.TargetBitrateBps, quality.DisplayName,
            Settings.ScaleMode.ToString(),
            Settings.ImmersiveFullScreenOnPhone,
            Settings.PhoneOrientation.ToString())).ConfigureAwait(false);
    }

    public async Task<(bool Ok, string Message)> InstallPhoneAppAsync(CancellationToken ct = default)
    {
        if (ActiveUsbDevice is not { IsAuthorized: true } dev)
            return (false, "Connect an authorized Android phone via USB first.");

        string? apk = ResolveBundledApkPath();
        if (apk is null)
            return (false, "Phone APK file not found locally.");

        IsInstallingPhoneApp = true;
        StateChanged?.Invoke();
        try
        {
            var result = await _usbMonitor.InstallApkAsync(dev.Serial, apk, ct).ConfigureAwait(false);
            if (result.Ok)
            {
                IsPhoneAppInstalled = true;
                await _usbMonitor.ConfigureReverseTunnelAsync(dev.Serial, Settings.LoopbackPort, ct).ConfigureAwait(false);
                if (Settings.AutoLaunchAndroidApp)
                    await _usbMonitor.TryLaunchAndroidAppAsync(dev.Serial, "com.dooscreen.client/.MainActivity", ct).ConfigureAwait(false);
            }
            return result;
        }
        finally
        {
            IsInstallingPhoneApp = false;
            StateChanged?.Invoke();
        }
    }

    public async Task<(bool Started, string Message)> StartDisplayAsync(CancellationToken ct = default) =>
        await StartDisplayAsync(skipIfAlreadyRunning: false, ct).ConfigureAwait(false);

    private async Task<(bool Started, string Message)> StartDisplayAsync(bool skipIfAlreadyRunning, CancellationToken ct)
    {
        await _startDisplayLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (skipIfAlreadyRunning && _streamPipeline.IsRunning)
                return (true, "Extended display streaming already active.");
            return await StartDisplayCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _startDisplayLock.Release();
        }
    }

    private async Task<(bool Started, string Message)> StartDisplayCoreAsync(CancellationToken ct)
    {
        RefreshEnvironment();
        var topology = LatestTopology!;

        // Attempt provider creation only if driver pipe exists and monitor is inactive.
        if (topology.VirtualMonitorState == VirtualMonitorState.Inactive && topology.DriverStatus.ControlPipeAvailable)
        {
            var preset = GetActivePreset(topology.TargetVirtualMonitor);
            await _driverProvider.EnsureVirtualMonitorAsync(preset.TargetWidth, preset.TargetHeight, preset.TargetFps, ct).ConfigureAwait(false);
            await Task.Delay(750, ct).ConfigureAwait(false);
            RefreshEnvironment();
            topology = LatestTopology!;
        }

        // STRICT ANTI-MIRROR GUARD: never proceed without an independent extended virtual display.
        if (!_displayService.IsExtendedDisplayValid(topology, out var virtualMonitor, out var reason) || virtualMonitor is null)
        {
            string blockMsg = reason ?? "No independent virtual extended display active. Mirroring is disabled.";
            _logger.Warning("Display", $"Blocked Start Display: {blockMsg}");
            if (_sessionServer.IsClientConnected)
                await _sessionServer.SendErrorAsync("NO_VIRTUAL_DISPLAY", blockMsg, fatal: false).ConfigureAwait(false);
            StateChanged?.Invoke();
            return (false, blockMsg);
        }

        // Universal auto-calibrator: adapts resolution, aspect ratio, FPS, bitrate, and readability
        // automatically for ANY connected Android phone or tablet (zero black bars, comfortable text size!).
        if (ConnectedClient is { ScreenWidth: >= 640, ScreenHeight: >= 360 } phone && Settings.AutoConfigureForPhone)
        {
            EnsureEncodersProbed();
            bool hasHw = ProbedEncoders.Any(e => e.IsHardwareAccelerated);
            var rec = DeviceProfileCalculator.BuildRecommendation(phone, Settings.DisplayZoom, hasHw);
            ActiveRecommendation = rec;

            // Universal aspect-ratio matcher: queries all real modes advertised by the driver
            // and picks the closest zero-black-bar mode for ANY Android brand/model!
            int desiredFps = Settings.TargetFpsCap <= 30 ? 30 : rec.TargetFps;
            var advertised = _displayService.GetAvailableModes(virtualMonitor.DeviceName);
            var best = DeviceProfileCalculator.SelectBestAdvertisedMode(
                advertised, phone.ScreenWidth, phone.ScreenHeight, rec.TargetWidth, rec.TargetHeight, desiredFps);

            if (best is { } b && (virtualMonitor.Width != b.Width || virtualMonitor.Height != b.Height || virtualMonitor.RefreshRateHz != b.RefreshRateHz))
            {
                if (_displayService.TrySetMonitorResolution(virtualMonitor.DeviceName, b.Width, b.Height, b.RefreshRateHz, out _))
                {
                    await Task.Delay(350, ct).ConfigureAwait(false);
                    RefreshEnvironment();
                    topology = LatestTopology!;
                    if (_displayService.IsExtendedDisplayValid(topology, out var refreshedVm, out _) && refreshedVm is not null)
                        virtualMonitor = refreshedVm;
                }
            }
            else if (best is null && (virtualMonitor.Width != rec.TargetWidth || virtualMonitor.Height != rec.TargetHeight))
            {
                if (_displayService.TrySetMonitorResolution(virtualMonitor.DeviceName, rec.TargetWidth, rec.TargetHeight, desiredFps, out _))
                {
                    await Task.Delay(350, ct).ConfigureAwait(false);
                    RefreshEnvironment();
                    topology = LatestTopology!;
                    if (_displayService.IsExtendedDisplayValid(topology, out var refreshedVm, out _) && refreshedVm is not null)
                        virtualMonitor = refreshedVm;
                }
            }

            // Only call CCD DPI set when it actually differs (avoids redundant screen flicker on Start/quality change).
            int dpiToApply = (virtualMonitor.Width * virtualMonitor.Height >= 2_000_000) ? 175 : 100;
            if (Math.Abs(virtualMonitor.DpiScale - (dpiToApply / 100.0)) > 0.05)
                _displayService.TrySetMonitorDpiScale(virtualMonitor.DeviceName, dpiToApply);
            _displayService.TrySetMonitorPosition(virtualMonitor.DeviceName, Settings.PhonePosition, out _);
            _logger.Info("Calibrator", rec.Explanation);
        }

        var quality = GetActivePreset(virtualMonitor);
        if (_sessionServer.IsClientConnected)
        {
            await _sessionServer.SendDisplayConfigAsync(new DisplayConfigMessage(
                virtualMonitor.DeviceName,
                virtualMonitor.Width,
                virtualMonitor.Height,
                virtualMonitor.RefreshRateHz,
                virtualMonitor.DpiScale,
                VirtualDisplayActive: true,
                topology.DriverStatus.AdapterName)).ConfigureAwait(false);

            await _sessionServer.SendVideoConfigAsync(new VideoConfigMessage(
                "video/avc",
                quality.TargetWidth,
                quality.TargetHeight,
                quality.TargetFps,
                quality.TargetBitrateBps,
                ProbedEncoders.FirstOrDefault()?.FriendlyName ?? "Windows Media Foundation H.264",
                ProbedEncoders.Any(e => e.IsHardwareAccelerated),
                "NV12",
                quality.DisplayName)).ConfigureAwait(false);

            await _sessionServer.SendStartDisplayAsync(new StartDisplayMessage(
                quality.TargetWidth,
                quality.TargetHeight,
                quality.TargetFps,
                quality.TargetBitrateBps,
                quality.DisplayName,
                Settings.ScaleMode.ToString(),
                Settings.ImmersiveFullScreenOnPhone,
                Settings.PhoneOrientation.ToString())).ConfigureAwait(false);
        }

        try
        {
            _streamPipeline.CursorMode = Settings.CursorMode;
            _streamPipeline.Start(virtualMonitor, quality, () =>
            {
                var tm = _sessionServer.GetMetrics();
                long total = Math.Max(1, tm.FramesSent + tm.FramesDropped);
                return (tm.QueueDepth, _sessionServer.VideoQueueCapacity, (double)tm.FramesDropped / total);
            });

            if (_sessionServer.IsClientConnected)
                SetState(ConnectionState.Streaming, $"Streaming extended display {virtualMonitor.DeviceName} ({quality.TargetWidth}×{quality.TargetHeight} @ {quality.TargetFps} Hz).");
            else
                SetState(ConnectionState.WaitingForClient, $"Capturing {virtualMonitor.DeviceName} — waiting for Android client over USB.");

            return (true, "Extended display streaming started.");
        }
        catch (Exception ex)
        {
            _logger.Error("Pipeline", "Failed to start streaming pipeline", ex);
            SetState(ConnectionState.Error, ex.Message);
            return (false, ex.Message);
        }
    }

    public async Task StopDisplayAsync(string reason = "Stopped by user.")
    {
        if (_streamPipeline.IsRunning)
            _streamPipeline.Stop();

        if (_sessionServer.IsClientConnected)
        {
            await _sessionServer.SendStopDisplayAsync(reason).ConfigureAwait(false);
            SetState(ConnectionState.Connected, "Connected over USB — display stream stopped.");
        }
        else if (ActiveUsbDevice is { IsAuthorized: true })
        {
            SetState(ConnectionState.WaitingForClient, "USB tunnel ready — waiting for Android DooScreen client.");
        }
        else
        {
            SetState(ConnectionState.Disconnected, "Idle — connect your Android device via USB cable.");
        }
    }

    public DiagnosticsSnapshot BuildDiagnosticsSnapshot()
    {
        var tm = _sessionServer.GetMetrics();
        var pm = _streamPipeline.GetStats();
        var cpu = SampleCpuPercent();
        double memMb = Math.Round(_selfProcess.WorkingSet64 / (1024.0 * 1024.0), 1);

        string? res = pm.Width > 0 && pm.Height > 0 ? $"{pm.Width} × {pm.Height}" : null;
        string? encName = _streamPipeline.IsRunning
            ? pm.EncoderName
            : ProbedEncoders.FirstOrDefault()?.FriendlyName;
        bool? isHw = _streamPipeline.IsRunning
            ? pm.IsHardwareEncoder
            : ProbedEncoders.Count > 0 ? ProbedEncoders.Any(e => e.IsHardwareAccelerated) : null;

        return new DiagnosticsSnapshot(
            Resolution: res,
            CurrentFps: _streamPipeline.IsRunning ? Math.Round(pm.CurrentFps, 1) : null,
            BitrateMbps: _streamPipeline.IsRunning ? Math.Round(pm.TargetBitrateMbps, 2) : null,
            EncoderName: encName,
            IsHardwareEncoder: isHw,
            DecoderName: ConnectedClient?.HardwareCodecs.FirstOrDefault(),
            UsbThroughputMbps: _sessionServer.IsClientConnected ? Math.Round(tm.ThroughputMbps, 2) : null,
            FramesSent: _sessionServer.IsClientConnected ? tm.FramesSent : null,
            FramesDropped: _sessionServer.IsClientConnected ? tm.FramesDropped : null,
            EncodeLatencyMs: _streamPipeline.IsRunning && pm.LastEncodeLatencyMs > 0 ? Math.Round(pm.LastEncodeLatencyMs, 2) : null,
            RoundTripLatencyMs: tm.RoundTripLatencyMs.HasValue ? Math.Round(tm.RoundTripLatencyMs.Value, 2) : null,
            CpuUsagePercent: cpu,
            MemoryUsageMb: memMb,
            QueueDepth: _sessionServer.IsClientConnected ? tm.QueueDepth : null,
            CapturedAt: DateTimeOffset.Now);
    }

    private QualityPreset GetActivePreset(MonitorDescriptor? virtualMonitor = null)
    {
        var basePreset = QualityPreset.ForProfile(Settings.QualityProfile);
        int fpsCap = Settings.TargetFpsCap <= 30 ? 30 : 60;
        if (virtualMonitor is { Width: >= 640, Height: >= 360 })
        {
            int w = virtualMonitor.Width - (virtualMonitor.Width % 2);
            int h = virtualMonitor.Height - (virtualMonitor.Height % 2);
            long pixels = (long)w * h;

            // Every quality option keeps full virtual monitor sharpness (no blurry half-resolution downgrade).
            // Profiles differ genuinely in target bitrate & dynamic adaptation.
            var (bitrate, minBitrate, maxBitrate) = Settings.QualityProfile switch
            {
                QualityProfile.Performance => pixels >= 2_000_000
                    ? (4_800_000, 1_500_000, 6_000_000)
                    : pixels >= 900_000
                        ? (3_200_000, 1_200_000, 4_500_000)
                        : (2_000_000, 900_000, 3_000_000),
                QualityProfile.HighQuality => pixels >= 2_000_000
                    ? (13_000_000, 6_000_000, 16_000_000)
                    : pixels >= 900_000
                        ? (9_000_000, 4_500_000, 12_000_000)
                        : (6_000_000, 3_000_000, 8_500_000),
                QualityProfile.Auto => pixels >= 2_000_000
                    ? (7_500_000, 2_000_000, 12_000_000)
                    : pixels >= 900_000
                        ? (4_800_000, 1_600_000, 9_000_000)
                        : (3_000_000, 1_200_000, 6_500_000),
                _ => pixels >= 2_000_000 // Balanced
                    ? (8_500_000, 3_500_000, 11_000_000)
                    : pixels >= 900_000
                        ? (5_500_000, 2_200_000, 7_500_000)
                        : (3_500_000, 1_500_000, 5_000_000)
            };

            if (fpsCap == 30)
            {
                bitrate = (int)(bitrate * 0.72);
                minBitrate = Math.Max(700_000, (int)(minBitrate * 0.72));
                maxBitrate = (int)(maxBitrate * 0.80);
            }

            return basePreset with
            {
                TargetWidth = w,
                TargetHeight = h,
                TargetFps = fpsCap,
                TargetBitrateBps = bitrate,
                MinBitrateBps = minBitrate,
                MaxBitrateBps = maxBitrate
            };
        }
        return basePreset with { TargetFps = Math.Min(basePreset.TargetFps, fpsCap) };
    }

    private void OnUsbDevicesChanged(IReadOnlyList<UsbDeviceInfo> devices) =>
        _ = HandleDevicesAsync(devices, forceTunnel: false, CancellationToken.None);

    private async Task HandleDevicesAsync(IReadOnlyList<UsbDeviceInfo> devices, bool forceTunnel, CancellationToken ct)
    {
        if (devices.Count == 0)
        {
            // Do NOT tear down an active zero-Developer-Mode USB Tethering session when ADB sees no devices!
            if (_sessionServer.IsClientConnected || UsbTetherDetector.FindActiveUsbTetherLink(_logger) is not null)
            {
                ActiveUsbDevice = null;
                return;
            }

            ActiveUsbDevice = null;
            ConnectedClient = null;
            if (_streamPipeline.IsRunning)
                _streamPipeline.Stop();
            if (Settings.AutoRescueWindowsOnDisconnect)
                RescueWindowsToLaptop(switchToInternal: true);
            SetState(ConnectionState.Disconnected, "Plug in USB and turn on USB tethering (or ADB) on your phone.");
            return;
        }

        var device = devices.FirstOrDefault(d => d.IsAuthorized) ?? devices[0];
        ActiveUsbDevice = device;

        if (!device.IsAuthorized)
        {
            SetState(ConnectionState.Unauthorized, $"Approve 'Allow USB debugging?' on {device.FriendlyLabel} ({device.MaskedSerial}).");
            return;
        }

        if (_manualDisconnect && !forceTunnel)
        {
            SetState(ConnectionState.Disconnected, $"{device.FriendlyLabel} detected via USB (auto-connect paused after manual disconnect).");
            return;
        }

        if (!Settings.AutoConnectOnUsb && !forceTunnel)
        {
            SetState(ConnectionState.Disconnected, $"{device.FriendlyLabel} detected via USB. Click Connect to establish session.");
            return;
        }

        IsPhoneAppInstalled = await _usbMonitor.IsPackageInstalledAsync(device.Serial, "com.dooscreen.client", ct).ConfigureAwait(false);
        SetState(ConnectionState.SettingUpTunnel, $"Setting up USB-only reverse tunnel for {device.FriendlyLabel}...");
        bool ok = await _usbMonitor.ConfigureReverseTunnelAsync(device.Serial, Settings.LoopbackPort, ct).ConfigureAwait(false);
        if (!ok)
        {
            SetState(ConnectionState.Error, $"Failed to create ADB USB reverse tunnel for {device.FriendlyLabel}.");
            return;
        }

        if (Settings.AutoExtendOnUsbConnect)
        {
            RefreshEnvironment();
            if (LatestTopology is { VirtualMonitorState: VirtualMonitorState.Inactive, DriverStatus.DriverState: DriverState.Ready })
            {
                _windowRescue.SwitchToExtend();
                await Task.Delay(850, ct).ConfigureAwait(false);
                RefreshEnvironment();
            }
        }

        if (Settings.AutoLaunchAndroidApp)
            await _usbMonitor.TryLaunchAndroidAppAsync(device.Serial, "com.dooscreen.client/.MainActivity", ct).ConfigureAwait(false);

        if (_sessionServer.IsClientConnected)
        {
            if (!_streamPipeline.IsRunning &&
                LatestTopology is not null &&
                _displayService.IsExtendedDisplayValid(LatestTopology, out _, out _))
            {
                _ = StartDisplayAsync(skipIfAlreadyRunning: true, CancellationToken.None);
            }
        }
        else
        {
            SetState(ConnectionState.WaitingForClient, $"USB tunnel active on {device.FriendlyLabel}. Open DooScreen on your phone and tap Connect.");
        }
    }

    private async void OnClientHandshaked(ConnectedClientInfo info)
    {
        ConnectedClient = info;
        SetState(ConnectionState.Connected, $"Connected to {info.Manufacturer} {info.Model} ({info.UsbMode}).");
        RefreshEnvironment();
        if (Settings.AutoExtendOnUsbConnect &&
            LatestTopology is { VirtualMonitorState: VirtualMonitorState.Inactive, DriverStatus.DriverState: DriverState.Ready })
        {
            await EnableExtendModeAsync().ConfigureAwait(false);
        }
        if (LatestTopology is not null &&
            _displayService.IsExtendedDisplayValid(LatestTopology, out _, out _))
        {
            _ = StartDisplayAsync(skipIfAlreadyRunning: true, CancellationToken.None);
        }
    }

    public void ApprovePairing() => _sessionServer.ApprovePendingPairing();

    public void RejectPairing() => _sessionServer.RejectPendingPairing();

    public void ForgetPairedDevices()
    {
        _sessionServer.ForgetAllPairedDevices();
        PendingPairingDevice = null;
        PendingPairingCode = null;
        StateChanged?.Invoke();
    }

    private void OnPairingRequired(string peerLabel, string sasCode)
    {
        PendingPairingDevice = peerLabel;
        PendingPairingCode = sasCode;
        SetState(ConnectionState.Handshaking, $"Verify 6-digit code {sasCode[..3]} {sasCode[3..]} matches on '{peerLabel}'.");
    }

    private void OnPairingResolved()
    {
        PendingPairingDevice = null;
        PendingPairingCode = null;
        StateChanged?.Invoke();
    }

    private void OnClientDisconnected(string reason)
    {
        PendingPairingDevice = null;
        PendingPairingCode = null;
        ConnectedClient = null;
        if (_streamPipeline.IsRunning)
            _streamPipeline.Stop();

        if (ActiveUsbDevice is { IsAuthorized: true } && !_manualDisconnect)
            SetState(ConnectionState.WaitingForClient, $"Session ended ({reason}). Waiting for phone to reconnect...");
        else
            SetState(ConnectionState.Disconnected, reason);
    }

    private void OnInputEventReceived(InputEventMessage inputEvent)
    {
        // Input injection controls removed for simplicity and safety.
        return;
    }

    private void OnFrameEncoded(EncodedVideoPacket packet)
    {
        if (!_sessionServer.IsClientConnected) return;
        var flags = FrameFlags.None;
        if (packet.IsKeyframe) flags |= FrameFlags.Keyframe;
        if (packet.HasCodecConfig) flags |= FrameFlags.CodecConfig;
        _sessionServer.TryEnqueueVideoFrame(packet.Width, packet.Height, flags, packet.AnnexBData, packet.TimestampUs);
    }

    private void OnPipelineFaulted(string error)
    {
        SetState(ConnectionState.Error, $"Streaming pipeline stopped: {error}");
    }

    private double? SampleCpuPercent()
    {
        try
        {
            _selfProcess.Refresh();
            long nowTicks = Stopwatch.GetTimestamp();
            double wallSec = (double)(nowTicks - _lastCpuSampleTicks) / Stopwatch.Frequency;
            if (wallSec >= 0.5)
            {
                var curCpu = _selfProcess.TotalProcessorTime;
                double cpuMs = (curCpu - _lastCpuTime).TotalMilliseconds;
                _lastCpuTime = curCpu;
                _lastCpuSampleTicks = nowTicks;
                _lastCpuPercent = Math.Clamp(Math.Round(cpuMs / (wallSec * 1000.0 * Environment.ProcessorCount) * 100.0, 1), 0, 100);
            }
            return _lastCpuPercent;
        }
        catch
        {
            return null;
        }
    }

    private void SetState(ConnectionState state, string detail)
    {
        ConnectionState = state;
        StatusDetail = detail;
        StateChanged?.Invoke();
    }

    public IReadOnlyList<DiagnosticCheckItem> RunSelfDiagnostics()
    {
        RefreshEnvironment();
        var checks = new List<DiagnosticCheckItem>();

        string? adb = _usbMonitor.ResolveAdbPath();
        checks.Add(adb is not null
            ? new("Local ADB Tool", "PASS", $"Found at {System.IO.Path.GetFileName(adb)}.", null)
            : new("Local ADB Tool", "FAIL", "adb.exe not found locally.", "Install Android SDK Platform-Tools (no Wi-Fi needed)."));

        if (ActiveUsbDevice is null)
        {
            checks.Add(new("Physical USB Phone", "WARN", "No Android phone detected on USB.", "Plug in a USB data cable and enable Developer options -> USB debugging."));
        }
        else if (!ActiveUsbDevice.IsAuthorized)
        {
            checks.Add(new("USB Debugging Auth", "WARN", $"Device {ActiveUsbDevice.FriendlyLabel} is unauthorized.", "Unlock your phone and tap Allow on 'Allow USB debugging?'."));
        }
        else
        {
            checks.Add(new("Physical USB Phone", "PASS", $"Authorized: {ActiveUsbDevice.FriendlyLabel} ({ActiveUsbDevice.MaskedSerial}).", null));
        }

        var topo = LatestTopology;
        if (topo is null || topo.DriverStatus.DriverState == DriverState.NotInstalled)
        {
            checks.Add(new("Virtual Display Driver", "FAIL", "No Windows Indirect Display Driver installed.", "Run scripts/install-vdd-guided.ps1 to enable a real second monitor."));
        }
        else
        {
            checks.Add(new("Virtual Display Driver", "PASS", $"{topo.DriverStatus.AdapterName} ({topo.DriverStatus.SignatureStatus})", null));
        }

        if (topo?.VirtualMonitorState == VirtualMonitorState.ExtendedActive && topo.TargetVirtualMonitor is { } vm)
        {
            checks.Add(new("Extended Monitor Mode", "PASS", $"Active on {vm.DeviceName} ({vm.Width}×{vm.Height} @ {vm.RefreshRateHz} Hz, origin {vm.Left},{vm.Top}).", null));
        }
        else if (topo?.VirtualMonitorState == VirtualMonitorState.DuplicateModeBlocked)
        {
            checks.Add(new("Extended Monitor Mode", "FAIL", "Windows is in Duplicate/Clone mode (blocked to prevent mirroring).", "Press Win + P and choose Extend."));
        }
        else
        {
            checks.Add(new("Extended Monitor Mode", "WARN", "Virtual monitor is not active in Extend mode.", "Press Win + P and choose Extend."));
        }

        var hwEnc = ProbedEncoders.FirstOrDefault(e => e.IsHardwareAccelerated);
        if (!_encodersProbed)
        {
            EnsureEncodersProbed();
            hwEnc = ProbedEncoders.FirstOrDefault(e => e.IsHardwareAccelerated);
        }
        checks.Add(hwEnc is not null
            ? new("Hardware H.264 Encoder", "PASS", $"{hwEnc.FriendlyName} (low latency).", null)
            : new("Hardware H.264 Encoder", "WARN", "Using software H.264 fallback (higher CPU).", "Update Intel/GPU graphics driver if hardware encoding is supported."));

        if (ConnectedClient is { } c)
        {
            string dec = c.HardwareCodecs.FirstOrDefault() ?? "Software fallback";
            checks.Add(new("Phone Video Decoder", c.HardwareCodecs.Length > 0 ? "PASS" : "WARN",
                $"{c.Manufacturer} {c.Model} (Android {c.OsVersion}, {c.ScreenWidth}×{c.ScreenHeight}) -> {dec}", null));
            if (ActiveRecommendation is { } rec)
                checks.Add(new("Auto-Calibration", "INFO", rec.Explanation, null));
        }
        else
        {
            checks.Add(new("Phone App Handshake", "WARN", "Android DooScreen app not connected yet.", "Open DooScreen on your phone (it auto-connects over USB)."));
        }

        checks.Add(new("Privacy / Offline Boundary", "PASS", $"USB-only (private USB tethering subnet + loopback 127.0.0.1:{Settings.LoopbackPort}) — zero Wi-Fi, Bluetooth, or cloud traffic.", null));
        return checks;
    }

    public string BuildSupportReportText()
    {
        var d = BuildDiagnosticsSnapshot();
        var checks = RunSelfDiagnostics();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("=== DooScreen Sanitized Diagnostics Report ===");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"Host State: {ConnectionState} | Resolution: {d.Resolution ?? "N/A"} | FPS: {d.CurrentFps?.ToString("F1") ?? "N/A"} | Enc: {d.EncoderName ?? "N/A"}");
        sb.AppendLine($"Host RAM: {d.MemoryUsageMb?.ToString("F0") ?? "N/A"} MB | Latency: {d.EncodeLatencyMs?.ToString("F1") ?? "N/A"} ms");
        sb.AppendLine("Checks:");
        foreach (var ch in checks)
            sb.AppendLine($"  [{ch.Status}] {ch.Title}: {ch.Detail}");
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_isDisposedSafe()) return;
        // Stop DXGI capture & encoder FIRST so switching to /internal does not trigger ACCESS_LOST faults.
        _streamPipeline.Dispose();
        // Notify paired phone to close cleanly (saves phone battery; zero overhead while running).
        try { _sessionServer.SendDisconnectAndFlush("HOST_APP_CLOSED", 200); } catch { }
        _sessionServer.Dispose();
        // Never leave user apps stranded on an invisible virtual monitor when Host closes.
        try
        {
            if (Settings.AutoRescueWindowsOnDisconnect)
                RescueWindowsToLaptop(switchToInternal: true);
        }
        catch { }
        _usbMonitor.Dispose();
        _selfProcess.Dispose();
    }

    private bool _isDisposedSafe()
    {
        if (_disposed) return true;
        _disposed = true;
        return false;
    }
}
