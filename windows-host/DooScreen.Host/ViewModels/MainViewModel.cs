    using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DooScreen.Core.Models;
using DooScreen.Core.Services;
using DooScreen.Host.Services;

namespace DooScreen.Host.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly IReadOnlyDictionary<string, string> DeveloperLinks = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["website"] = "https://premsagarpandey.is-a.dev",
        ["email"] = "mailto:premsagarpandeycse@gmail.com",
        ["github"] = "https://github.com/premsagarpandey",
        ["linkedin"] = "https://www.linkedin.com/in/prem-sagar-pandey-2b0022382/"
    };

    private readonly HostOrchestrator _orchestrator;
    private readonly OfflineLogger _logger;
    private readonly StartupService _startupService;
    private readonly DooScreen.DisplayDriver.TaskbarSettingsService _taskbarService;
    private readonly IUsbDeviceMonitor _usbMonitor;
    private readonly Action<AppThemeMode> _applyTheme;
    private readonly Action _exitApplication;
    private readonly DispatcherTimer _metricsTimer;
    private bool _disposed;
    private bool _initializing = true;

    [ObservableProperty] private int _selectedPageIndex;
    [ObservableProperty] private string _connectionHeadline = "Disconnected";
    [ObservableProperty] private string _connectionBadgeKind = "Neutral"; // Neutral, Good, Warn, Bad
    [ObservableProperty] private string _statusDetail = "Plug in your phone with a USB cable.";
    [ObservableProperty] private string _deviceName = "No phone connected";
    [ObservableProperty] private string _driverSummary = "Not installed";
    [ObservableProperty] private string _displaySummary = "Not active";
    [ObservableProperty] private string? _blockingBannerMessage;
    [ObservableProperty] private string _actionFeedback = string.Empty;

    [ObservableProperty] private bool _canConnect = true;
    [ObservableProperty] private bool _canDisconnect;
    [ObservableProperty] private bool _canStartDisplay;
    [ObservableProperty] private bool _canStopDisplay;
    [ObservableProperty] private bool _isExtendedActive;
    [ObservableProperty] private bool _showInstallPhoneAppPrompt;
    [ObservableProperty] private bool _canInstallPhoneApp;
    [ObservableProperty] private bool _isInstallingPhoneApp;
    [ObservableProperty] private string _installButtonText = "Install app";
    [ObservableProperty] private bool _isPairingPending;
    [ObservableProperty] private string _pairingDeviceLabel = string.Empty;
    [ObservableProperty] private string _pairingCodeFormatted = string.Empty;
    [ObservableProperty] private string _pairedDevicesSummary = "No phones paired yet.";

    // Position (real Windows monitor placement: Left, Right, Top, Bottom)
    [ObservableProperty] private DisplayPosition _phonePosition = DisplayPosition.Right;
    [ObservableProperty] private string _positionSummary = "Phone sits to the right of your laptop.";
    public bool IsPositionLeft => PhonePosition == DisplayPosition.Left;
    public bool IsPositionRight => PhonePosition == DisplayPosition.Right;
    public bool IsPositionTop => PhonePosition == DisplayPosition.Top;
    public bool IsPositionBottom => PhonePosition == DisplayPosition.Bottom;
    public int PhoneBoxRow => PhonePosition switch
    {
        DisplayPosition.Top => 0,
        DisplayPosition.Bottom => 2,
        _ => 1
    };
    public int PhoneBoxColumn => PhonePosition switch
    {
        DisplayPosition.Left => 0,
        DisplayPosition.Right => 2,
        _ => 1
    };
    public double PhoneBoxWidth => PhonePosition is DisplayPosition.Top or DisplayPosition.Bottom ? 56 : 38;
    public double PhoneBoxHeight => PhonePosition is DisplayPosition.Top or DisplayPosition.Bottom ? 20 : 28;

    // Practical upfront toggles
    [ObservableProperty] private bool _showTaskbarOnPhone;
    [ObservableProperty] private bool _showPhoneAppsOnLaptopTaskbar;
    [ObservableProperty] private bool _immersiveFullScreenOnPhone;
    [ObservableProperty] private bool _syncWithLaptopPower;
    [ObservableProperty] private bool _isRefreshing;

    // Segmented controls
    [ObservableProperty] private DisplayZoomPreset _selectedDisplayZoom;
    [ObservableProperty] private QualityProfile _selectedQualityProfile;
    [ObservableProperty] private ScaleMode _selectedScaleMode;
    [ObservableProperty] private PhoneOrientation _selectedOrientation;
    [ObservableProperty] private CursorMode _selectedCursorMode;
    [ObservableProperty] private AppThemeMode _selectedThemeMode;
    [ObservableProperty] private int _targetFpsCap = 60;

    public bool IsOrientAuto => SelectedOrientation == PhoneOrientation.Auto;
    public bool IsOrientNormal => SelectedOrientation == PhoneOrientation.Landscape;
    public bool IsOrientFlipped => SelectedOrientation == PhoneOrientation.ReverseLandscape;

    public bool IsCursorNormal => SelectedCursorMode == CursorMode.Normal;
    public bool IsCursorLarge => SelectedCursorMode == CursorMode.Large;
    public bool IsCursorHighlight => SelectedCursorMode == CursorMode.Highlight;

    public bool IsFps30 => TargetFpsCap <= 30;
    public bool IsFps60 => TargetFpsCap > 30;

    public bool IsZoomAuto => SelectedDisplayZoom == DisplayZoomPreset.Auto;
    public bool IsZoomSuperLarge => SelectedDisplayZoom == DisplayZoomPreset.SuperLarge;
    public bool IsZoomExtraLarge => SelectedDisplayZoom == DisplayZoomPreset.ExtraLarge;
    public bool IsZoomLarge => SelectedDisplayZoom == DisplayZoomPreset.Large;
    public bool IsZoomNative => SelectedDisplayZoom == DisplayZoomPreset.NativeSharp;
    public string ZoomHint { get; private set; } = string.Empty;

    public bool IsQualityAuto => SelectedQualityProfile == QualityProfile.Auto;
    public bool IsQualityPerformance => SelectedQualityProfile == QualityProfile.Performance;
    public bool IsQualityBalanced => SelectedQualityProfile == QualityProfile.Balanced;
    public bool IsQualityHigh => SelectedQualityProfile == QualityProfile.HighQuality;

    public bool IsScaleFit => SelectedScaleMode == ScaleMode.Fit;
    public bool IsScaleFill => SelectedScaleMode == ScaleMode.Fill;

    public bool IsThemeSystem => SelectedThemeMode == AppThemeMode.System;
    public bool IsThemeLight => SelectedThemeMode == AppThemeMode.Light;
    public bool IsThemeDark => SelectedThemeMode == AppThemeMode.Dark;

    // Options page toggles
    [ObservableProperty] private bool _autoConfigureForPhone;
    [ObservableProperty] private bool _autoExtendOnUsbConnect;
    [ObservableProperty] private bool _autoRescueWindowsOnDisconnect;
    [ObservableProperty] private bool _autoConnectOnUsb;
    [ObservableProperty] private bool _autoLaunchAndroidApp;
    [ObservableProperty] private bool _launchAtWindowsStartup;
    [ObservableProperty] private bool _minimizeToTrayOnClose;

    // Status page readings
    [ObservableProperty] private string _diagResolution = "Not active";
    [ObservableProperty] private string _diagFps = "Not active";
    [ObservableProperty] private string _diagBitrate = "Not active";
    [ObservableProperty] private string _diagThroughput = "Not active";
    [ObservableProperty] private string _diagEncodeLatency = "Not active";
    [ObservableProperty] private string _diagRttLatency = "Not active";
    [ObservableProperty] private string _diagDrops = "Not active";
    [ObservableProperty] private string _diagCpu = "—";
    [ObservableProperty] private string _diagMemory = "—";
    [ObservableProperty] private string _diagEncoder = "—";
    [ObservableProperty] private string _diagDecoder = "—";
    [ObservableProperty] private string _driverSignatureText = "—";

    public ObservableCollection<LogEntry> RecentLogs { get; } = new();
    public ObservableCollection<DiagnosticCheckItem> SelfChecks { get; } = new();

    public MainViewModel(
        HostOrchestrator orchestrator,
        OfflineLogger logger,
        StartupService startupService,
        DooScreen.DisplayDriver.TaskbarSettingsService taskbarService,
        IUsbDeviceMonitor usbMonitor,
        Action<AppThemeMode> applyTheme,
        Action exitApplication)
    {
        _orchestrator = orchestrator;
        _logger = logger;
        _startupService = startupService;
        _taskbarService = taskbarService;
        _usbMonitor = usbMonitor;
        _applyTheme = applyTheme;
        _exitApplication = exitApplication;

        var s = orchestrator.Settings;
        var (showTb, sepTb) = _taskbarService.ReadCurrent();
        _showTaskbarOnPhone = showTb;
        _showPhoneAppsOnLaptopTaskbar = !sepTb;
        _phonePosition = s.PhonePosition;
        _targetFpsCap = s.TargetFpsCap <= 30 ? 30 : 60;
        _selectedQualityProfile = s.QualityProfile;
        _selectedDisplayZoom = s.DisplayZoom;
        _selectedScaleMode = s.ScaleMode;
        _selectedOrientation = s.PhoneOrientation;
        _selectedCursorMode = s.CursorMode;
        _selectedThemeMode = s.Theme;
        _autoConfigureForPhone = s.AutoConfigureForPhone;
        _autoExtendOnUsbConnect = s.AutoExtendOnUsbConnect;
        _autoRescueWindowsOnDisconnect = s.AutoRescueWindowsOnDisconnect;
        _immersiveFullScreenOnPhone = s.ImmersiveFullScreenOnPhone;
        _syncWithLaptopPower = s.SyncWithLaptopPower;
        _autoConnectOnUsb = s.AutoConnectOnUsb;
        _autoLaunchAndroidApp = s.AutoLaunchAndroidApp;
        _launchAtWindowsStartup = _startupService.IsEnabled();
        _minimizeToTrayOnClose = s.MinimizeToTrayOnClose;
        UpdateZoomHint();
        _initializing = false;

        _orchestrator.StateChanged += OnBackendStateChanged;
        _logger.EntryWritten += OnLogEntryWritten;

        foreach (var entry in _logger.GetRecentEntries().TakeLast(80))
            RecentLogs.Add(entry);

        SyncFromOrchestrator();

        _metricsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _metricsTimer.Tick += (_, _) =>
        {
            // Ultra-low power: only sample CPU/RAM/metrics when the user is actually viewing the Status tab.
            if (SelectedPageIndex == 2 &&
                Application.Current?.MainWindow is { IsVisible: true, WindowState: not WindowState.Minimized })
                UpdateDiagnostics();
        };
        _metricsTimer.Start();
    }

    partial void OnPhonePositionChanged(DisplayPosition value)
    {
        OnPropertyChanged(nameof(IsPositionLeft));
        OnPropertyChanged(nameof(IsPositionRight));
        OnPropertyChanged(nameof(IsPositionTop));
        OnPropertyChanged(nameof(IsPositionBottom));
        OnPropertyChanged(nameof(PhoneBoxRow));
        OnPropertyChanged(nameof(PhoneBoxColumn));
        OnPropertyChanged(nameof(PhoneBoxWidth));
        OnPropertyChanged(nameof(PhoneBoxHeight));
        PositionSummary = value switch
        {
            DisplayPosition.Left => "Phone sits to the left of your laptop.",
            DisplayPosition.Top => "Phone sits above your laptop.",
            DisplayPosition.Bottom => "Phone sits below your laptop.",
            _ => "Phone sits to the right of your laptop."
        };
    }

    partial void OnTargetFpsCapChanged(int value)
    {
        OnPropertyChanged(nameof(IsFps30));
        OnPropertyChanged(nameof(IsFps60));
        PersistSettings();
    }

    partial void OnSelectedDisplayZoomChanged(DisplayZoomPreset value)
    {
        OnPropertyChanged(nameof(IsZoomAuto));
        OnPropertyChanged(nameof(IsZoomSuperLarge));
        OnPropertyChanged(nameof(IsZoomExtraLarge));
        OnPropertyChanged(nameof(IsZoomLarge));
        OnPropertyChanged(nameof(IsZoomNative));
        UpdateZoomHint();
        PersistSettings();
    }

    public string QualityHint => SelectedQualityProfile switch
    {
        QualityProfile.Performance => "Full sharpness at lower bitrate (2–5 Mbps) — lowest power.",
        QualityProfile.Balanced => "Full sharpness at balanced bitrate (3.5–8.5 Mbps).",
        QualityProfile.HighQuality => "Full sharpness at high bitrate (6–13 Mbps) — crispest video.",
        _ => "Full sharpness — adapts bitrate automatically to prevent lag."
    };

    partial void OnSelectedQualityProfileChanged(QualityProfile value)
    {
        OnPropertyChanged(nameof(IsQualityAuto));
        OnPropertyChanged(nameof(IsQualityPerformance));
        OnPropertyChanged(nameof(IsQualityBalanced));
        OnPropertyChanged(nameof(IsQualityHigh));
        OnPropertyChanged(nameof(QualityHint));
        PersistSettings();
    }

    partial void OnSelectedScaleModeChanged(ScaleMode value)
    {
        OnPropertyChanged(nameof(IsScaleFit));
        OnPropertyChanged(nameof(IsScaleFill));
        PersistSettings();
    }

    partial void OnSelectedThemeModeChanged(AppThemeMode value)
    {
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
        _applyTheme(value);
        PersistSettings();
    }

    partial void OnShowTaskbarOnPhoneChanged(bool value)
    {
        if (!_initializing)
        {
            _taskbarService.Apply(value, !ShowPhoneAppsOnLaptopTaskbar);
            ActionFeedback = value ? "Taskbar on phone turned on." : "Taskbar on phone turned off.";
        }
        PersistSettings();
    }

    partial void OnShowPhoneAppsOnLaptopTaskbarChanged(bool value)
    {
        if (!_initializing)
        {
            _taskbarService.Apply(ShowTaskbarOnPhone, !value);
            ActionFeedback = value
                ? "Phone apps will also appear on your laptop taskbar."
                : "Phone apps hidden from your laptop taskbar.";
        }
        PersistSettings();
    }

    partial void OnSelectedOrientationChanged(PhoneOrientation value)
    {
        OnPropertyChanged(nameof(IsOrientAuto));
        OnPropertyChanged(nameof(IsOrientNormal));
        OnPropertyChanged(nameof(IsOrientFlipped));
        PersistSettings();
    }

    partial void OnSelectedCursorModeChanged(CursorMode value)
    {
        OnPropertyChanged(nameof(IsCursorNormal));
        OnPropertyChanged(nameof(IsCursorLarge));
        OnPropertyChanged(nameof(IsCursorHighlight));
        if (!_initializing)
            _orchestrator.SetCursorModeLive(value);
    }

    partial void OnImmersiveFullScreenOnPhoneChanged(bool value)
    {
        PersistSettings();
        if (!_initializing && _orchestrator.IsStreaming)
            _ = _orchestrator.SendLivePhonePreferencesAsync();
        if (!_initializing)
            ActionFeedback = value ? "Full screen on phone turned on." : "Full screen on phone turned off.";
    }

    partial void OnSyncWithLaptopPowerChanged(bool value)
    {
        PersistSettings();
        if (!_initializing)
            ActionFeedback = value
                ? "Phone display will sleep and wake with your laptop screen."
                : "Phone display will stay independent when laptop screen turns off.";
    }

    partial void OnAutoConfigureForPhoneChanged(bool value) => PersistSettings();
    partial void OnAutoExtendOnUsbConnectChanged(bool value) => PersistSettings();
    partial void OnAutoRescueWindowsOnDisconnectChanged(bool value) => PersistSettings();
    partial void OnAutoConnectOnUsbChanged(bool value) => PersistSettings();
    partial void OnAutoLaunchAndroidAppChanged(bool value) => PersistSettings();
    partial void OnMinimizeToTrayOnCloseChanged(bool value) => PersistSettings();

    partial void OnLaunchAtWindowsStartupChanged(bool value)
    {
        _startupService.SetEnabled(value);
        PersistSettings();
    }

    private void UpdateZoomHint()
    {
        ZoomHint = SelectedDisplayZoom switch
        {
            DisplayZoomPreset.Auto => "Picks a comfortable size for the connected phone.",
            DisplayZoomPreset.SuperLarge => "Biggest text and buttons (easiest to read).",
            DisplayZoomPreset.ExtraLarge => "Large, clear text with balanced workspace.",
            DisplayZoomPreset.Large => "Slightly smaller text, more room for apps.",
            DisplayZoomPreset.Medium => "Sharper picture, smaller text.",
            DisplayZoomPreset.NativeSharp => "Full phone resolution (small text on phones).",
            _ => string.Empty
        };
        OnPropertyChanged(nameof(ZoomHint));
    }

    private void PersistSettings()
    {
        if (_initializing) return;
        var updated = _orchestrator.Settings.Clone();
        updated.PhonePosition = PhonePosition;
        updated.TargetFpsCap = TargetFpsCap <= 30 ? 30 : 60;
        updated.QualityProfile = SelectedQualityProfile;
        updated.DisplayZoom = SelectedDisplayZoom;
        updated.ScaleMode = SelectedScaleMode;
        updated.PhoneOrientation = SelectedOrientation;
        updated.CursorMode = SelectedCursorMode;
        updated.Theme = SelectedThemeMode;
        updated.AutoConfigureForPhone = AutoConfigureForPhone;
        updated.AutoExtendOnUsbConnect = AutoExtendOnUsbConnect;
        updated.AutoRescueWindowsOnDisconnect = AutoRescueWindowsOnDisconnect;
        updated.SeparatePhoneTaskbar = !ShowPhoneAppsOnLaptopTaskbar;
        updated.ShowTaskbarOnPhone = ShowTaskbarOnPhone;
        updated.ImmersiveFullScreenOnPhone = ImmersiveFullScreenOnPhone;
        updated.SyncWithLaptopPower = SyncWithLaptopPower;
        updated.AutoConnectOnUsb = AutoConnectOnUsb;
        updated.AutoLaunchAndroidApp = AutoLaunchAndroidApp;
        updated.LaunchAtWindowsStartup = LaunchAtWindowsStartup;
        updated.MinimizeToTrayOnClose = MinimizeToTrayOnClose;
        updated.EnableInputForwarding = false;
        updated.EnableKeyboardForwarding = false;
        _orchestrator.SaveSettings(updated);
    }

    [RelayCommand] private void ExitApp() => _exitApplication();

    [RelayCommand]
    private void SelectPage(string pageIndex)
    {
        if (int.TryParse(pageIndex, out int idx))
        {
            SelectedPageIndex = idx;
            if (idx == 2) UpdateDiagnostics();
        }
    }

    [RelayCommand]
    private void SetPosition(string side)
    {
        var pos = side.ToLowerInvariant() switch
        {
            "left" => DisplayPosition.Left,
            "top" or "up" => DisplayPosition.Top,
            "bottom" or "down" => DisplayPosition.Bottom,
            _ => DisplayPosition.Right
        };
        PhonePosition = pos;
        var (_, msg) = _orchestrator.SetPhonePosition(pos);
        ActionFeedback = msg;
    }

    [RelayCommand]
    private async Task SetFpsAsync(string fpsText)
    {
        if (!int.TryParse(fpsText, out int fps)) return;
        TargetFpsCap = fps <= 30 ? 30 : 60;
        if (_orchestrator.IsStreaming)
        {
            var (started, msg) = await _orchestrator.StartDisplayAsync();
            ActionFeedback = started ? $"Frame rate set to {TargetFpsCap} fps." : msg;
        }
        else
        {
            ActionFeedback = $"Frame rate set to {TargetFpsCap} fps.";
        }
    }

    [RelayCommand]
    private async Task InstallPhoneAppAsync()
    {
        ActionFeedback = "Installing DooScreen app on your phone...";
        var (_, msg) = await _orchestrator.InstallPhoneAppAsync();
        ActionFeedback = msg;
    }

    [RelayCommand]
    private async Task EnableExtendModeAsync()
    {
        ActionFeedback = "Turning on Extend mode...";
        await _orchestrator.EnableExtendModeAsync();
        ActionFeedback = IsExtendedActive ? "Extend mode is on." : "Extend mode requested.";
    }

    [RelayCommand]
    private void SwitchLaptopOnly()
    {
        int moved = _orchestrator.RescueWindowsToLaptop(switchToInternal: true);
        ActionFeedback = moved > 0
            ? $"Switched to laptop only and moved {moved} window(s) back."
            : "Switched to laptop only.";
    }

    [RelayCommand]
    private async Task SetZoomAsync(string presetName)
    {
        if (!Enum.TryParse<DisplayZoomPreset>(presetName, out var preset)) return;
        SelectedDisplayZoom = preset;
        if (_orchestrator.IsStreaming || IsExtendedActive)
        {
            var (started, msg) = await _orchestrator.StartDisplayAsync();
            ActionFeedback = started ? "Text size updated." : msg;
        }
        else
        {
            ActionFeedback = "Text size saved for next connection.";
        }
    }

    [RelayCommand]
    private async Task SetQualityAsync(string profileName)
    {
        if (!Enum.TryParse<QualityProfile>(profileName, out var profile)) return;
        SelectedQualityProfile = profile;
        if (_orchestrator.IsStreaming)
        {
            var (started, msg) = await _orchestrator.StartDisplayAsync();
            ActionFeedback = started ? "Picture quality updated." : msg;
        }
    }

    [RelayCommand]
    private async Task SetScaleModeAsync(string modeName)
    {
        if (!Enum.TryParse<ScaleMode>(modeName, out var mode)) return;
        SelectedScaleMode = mode;
        if (_orchestrator.IsStreaming)
            await _orchestrator.SendLivePhonePreferencesAsync();
        ActionFeedback = mode == ScaleMode.Fill ? "Phone screen set to Fill." : "Phone screen set to Fit.";
    }

    [RelayCommand]
    private async Task SetOrientationAsync(string orientName)
    {
        if (!Enum.TryParse<PhoneOrientation>(orientName, out var orient)) return;
        SelectedOrientation = orient;
        if (_orchestrator.IsStreaming)
            await _orchestrator.SendLivePhonePreferencesAsync();
        ActionFeedback = orient switch
        {
            PhoneOrientation.Landscape => "Phone locked to standard landscape.",
            PhoneOrientation.ReverseLandscape => "Phone flipped 180° (USB port on opposite side).",
            _ => "Phone auto-rotates in landscape."
        };
    }

    [RelayCommand]
    private void SetCursorMode(string modeName)
    {
        if (!Enum.TryParse<CursorMode>(modeName, out var mode)) return;
        SelectedCursorMode = mode;
        ActionFeedback = mode switch
        {
            CursorMode.Large => "Large cursor enabled on phone.",
            CursorMode.Highlight => "Cursor highlight ring enabled on phone.",
            _ => "Standard cursor size enabled."
        };
    }

    [RelayCommand]
    private void SetTheme(string modeName)
    {
        if (Enum.TryParse<AppThemeMode>(modeName, out var mode))
            SelectedThemeMode = mode;
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        ActionFeedback = string.Empty;
        await _orchestrator.ConnectAsync();
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        ActionFeedback = string.Empty;
        await _orchestrator.DisconnectAsync();
    }

    [RelayCommand]
    private async Task StartDisplayAsync()
    {
        var (started, msg) = await _orchestrator.StartDisplayAsync();
        ActionFeedback = started ? "Phone display started." : msg;
    }

    [RelayCommand]
    private async Task StopDisplayAsync()
    {
        await _orchestrator.StopDisplayAsync();
        ActionFeedback = "Phone display stopped.";
    }

    [RelayCommand]
    private void RescueWindows()
    {
        int moved = _orchestrator.RescueWindowsToLaptop(switchToInternal: false);
        ActionFeedback = moved > 0
            ? $"Moved {moved} window(s) back to your laptop."
            : "All windows are already on your laptop.";
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        ActionFeedback = "Refreshing connection and display...";
        try
        {
            ActionFeedback = await _orchestrator.RepairAndRefreshAsync();
            UpdateDiagnostics();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private void RunSelfCheck()
    {
        SelfChecks.Clear();
        foreach (var item in _orchestrator.RunSelfDiagnostics())
            SelfChecks.Add(item);
        ActionFeedback = "Check complete.";
    }

    [RelayCommand]
    private void CopySupportReport()
    {
        try
        {
            Clipboard.SetText(_orchestrator.BuildSupportReportText());
            ActionFeedback = "Report copied to clipboard.";
        }
        catch (Exception ex)
        {
            ActionFeedback = $"Could not copy: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ApprovePairing()
    {
        _orchestrator.ApprovePairing();
        ActionFeedback = "Approved — waiting for your phone to tap Match.";
    }

    [RelayCommand]
    private void RejectPairing()
    {
        _orchestrator.RejectPairing();
        ActionFeedback = "Pairing rejected. No screen data was sent.";
    }

    [RelayCommand]
    private void ForgetPairedDevices()
    {
        _orchestrator.ForgetPairedDevices();
        ActionFeedback = "All paired phones removed. Next connection will ask for a 6-digit match.";
        SyncFromOrchestrator();
    }

    [RelayCommand]
    private void OpenWindowsDisplaySettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true }); }
        catch (Exception ex) { ActionFeedback = ex.Message; }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        try
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(_logger.LogDirectory);
            Process.Start(psi);
        }
        catch { }
    }

    [RelayCommand]
    private void OpenDeveloperLink(string? kind)
    {
        // Strict compile-time allowlist — never accepts arbitrary URLs.
        if (kind is null || !DeveloperLinks.TryGetValue(kind, out string? url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { ActionFeedback = $"Could not open link: {ex.Message}"; }
    }

    private void OnBackendStateChanged() =>
        Application.Current?.Dispatcher.BeginInvoke(SyncFromOrchestrator);

    private void OnLogEntryWritten(LogEntry entry) =>
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            RecentLogs.Add(entry);
            while (RecentLogs.Count > 120)
                RecentLogs.RemoveAt(0);
        });

    private void SyncFromOrchestrator()
    {
        var st = _orchestrator.ConnectionState;
        (ConnectionHeadline, ConnectionBadgeKind) = st switch
        {
            ConnectionState.Streaming => ("Phone display active", "Good"),
            ConnectionState.Connected => ("Phone connected", "Good"),
            ConnectionState.WaitingForClient => ("Open DooScreen on your phone", "Warn"),
            ConnectionState.SettingUpTunnel or ConnectionState.Handshaking => ("Connecting...", "Warn"),
            ConnectionState.Unauthorized => ("Allow USB debugging on phone", "Warn"),
            ConnectionState.SearchingUsb => ("Looking for phone...", "Warn"),
            ConnectionState.Reconnecting => ("Reconnecting...", "Warn"),
            ConnectionState.Error => ("Needs attention", "Bad"),
            _ => ("Disconnected", "Neutral")
        };

        StatusDetail = _orchestrator.StatusDetail;
        if (_orchestrator.ConnectedClient is { } client)
            DeviceName = $"{client.Manufacturer} {client.Model} · Android {client.OsVersion} · {client.ScreenWidth}×{client.ScreenHeight}";
        else if (_orchestrator.ActiveUsbDevice is { } usb)
            DeviceName = usb.FriendlyLabel;
        else
            DeviceName = "No phone connected";

        bool hasAuthorizedUsb = _orchestrator.ActiveUsbDevice is { IsAuthorized: true };
        bool apkAvailable = HostOrchestrator.ResolveBundledApkPath() is not null;
        IsInstallingPhoneApp = _orchestrator.IsInstallingPhoneApp;
        InstallButtonText = IsInstallingPhoneApp ? "Installing..." : "Install app";
        CanInstallPhoneApp = hasAuthorizedUsb && apkAvailable && !IsInstallingPhoneApp;
        ShowInstallPhoneAppPrompt = hasAuthorizedUsb && !_orchestrator.IsPhoneAppInstalled && apkAvailable;

        var topo = _orchestrator.LatestTopology;
        if (topo is not null)
        {
            DriverSummary = topo.DriverStatus.DriverState switch
            {
                DriverState.Ready => $"Ready ({topo.DriverStatus.AdapterName})",
                DriverState.InstalledUnsignedOrUntrusted => "Installed (unverified signature)",
                DriverState.InstalledNeedsConfiguration => "Installed (needs setup)",
                DriverState.NotInstalled => "Not installed",
                _ => "Unknown"
            };
            DriverSignatureText = topo.DriverStatus.SignatureStatus ?? "—";
            BlockingBannerMessage = topo.BlockingReason;

            IsExtendedActive = topo.VirtualMonitorState == VirtualMonitorState.ExtendedActive;
            if (topo.TargetVirtualMonitor is { } vm)
            {
                DisplaySummary = $"{vm.Width} × {vm.Height} · {vm.RefreshRateHz} Hz";
                var primary = topo.Monitors.FirstOrDefault(m => m.IsPrimary);
                if (primary is not null)
                    PhonePosition = DooScreen.DisplayDriver.WindowsCcdDisplayManager.InferRelativePosition(primary, vm);
            }
            else
            {
                DisplaySummary = topo.VirtualMonitorState == VirtualMonitorState.DuplicateModeBlocked
                    ? "Blocked (Duplicate mode)"
                    : "Not active";
            }
        }

        bool isPairing = _orchestrator.IsPairingPending && _orchestrator.PendingPairingCode is { Length: 6 };
        IsPairingPending = isPairing;
        if (isPairing)
        {
            string code = _orchestrator.PendingPairingCode!;
            PairingCodeFormatted = $"{code[..3]} {code[3..]}";
            PairingDeviceLabel = _orchestrator.PendingPairingDevice ?? "Android phone";
        }
        else
        {
            PairingCodeFormatted = string.Empty;
            PairingDeviceLabel = string.Empty;
        }
        int pairedCount = _orchestrator.PairedDeviceCount;
        PairedDevicesSummary = pairedCount switch
        {
            0 => "No phones paired yet (AES-256-GCM encrypted after 1-time 6-digit match).",
            1 => "1 phone paired (DPAPI-protected key, automatic encrypted USB resume).",
            _ => $"{pairedCount} phones paired (DPAPI-protected keys, automatic encrypted USB resume)."
        };

        CanConnect = st is ConnectionState.Disconnected or ConnectionState.Error or ConnectionState.Unauthorized;
        CanDisconnect = st is not ConnectionState.Disconnected;
        CanStartDisplay = !_orchestrator.IsStreaming && IsExtendedActive && !isPairing;
        CanStopDisplay = _orchestrator.IsStreaming;

        if (SelectedPageIndex == 2)
            UpdateDiagnostics();
    }

    private void UpdateDiagnostics()
    {
        var d = _orchestrator.BuildDiagnosticsSnapshot();
        DiagResolution = d.Resolution ?? "Not active";
        DiagFps = d.CurrentFps.HasValue ? $"{d.CurrentFps.Value:F1} fps" : "Not active";
        DiagBitrate = d.BitrateMbps.HasValue ? $"{d.BitrateMbps.Value:F2} Mbps" : "Not active";
        DiagThroughput = d.UsbThroughputMbps.HasValue ? $"{d.UsbThroughputMbps.Value:F2} Mbps" : "Not active";
        DiagEncodeLatency = d.EncodeLatencyMs.HasValue ? $"{d.EncodeLatencyMs.Value:F1} ms" : "Not active";
        DiagRttLatency = d.RoundTripLatencyMs.HasValue ? $"{d.RoundTripLatencyMs.Value:F1} ms" : "Not active";
        DiagDrops = d.FramesSent.HasValue && d.FramesDropped.HasValue
            ? $"{d.FramesDropped.Value} / {d.FramesSent.Value}"
            : "Not active";
        DiagCpu = d.CpuUsagePercent.HasValue ? $"{d.CpuUsagePercent.Value:F1}%" : "—";
        DiagMemory = d.MemoryUsageMb.HasValue ? $"{d.MemoryUsageMb.Value:F0} MB" : "—";
        DiagEncoder = d.EncoderName is not null
            ? $"{d.EncoderName} ({(d.IsHardwareEncoder == true ? "Hardware" : "Software")})"
            : "—";
        DiagDecoder = d.DecoderName ?? "—";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _metricsTimer.Stop();
        _orchestrator.StateChanged -= OnBackendStateChanged;
        _logger.EntryWritten -= OnLogEntryWritten;
    }
}
