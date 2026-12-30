using System.Management;
using DooScreen.Core.Models;
using DooScreen.Core.Services;

namespace DooScreen.Usb;

public sealed class UsbDeviceMonitor : IUsbDeviceMonitor
{
    private readonly AdbManager _adb;
    private readonly OfflineLogger _logger;
    private ManagementEventWatcher? _watcher;
    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private string _lastSignature = string.Empty;
    private bool _disposed;

    public event Action<IReadOnlyList<UsbDeviceInfo>>? DevicesChanged;
    public Func<bool>? ShouldPollAdb { get; set; }

    public UsbDeviceMonitor(OfflineLogger logger, string? customAdbPath = null)
    {
        _logger = logger;
        _adb = new AdbManager(logger, customAdbPath);
    }

    public string? ResolveAdbPath() => _adb.ResolveAdbPath();

    public Task<IReadOnlyList<UsbDeviceInfo>> ScanDevicesAsync(CancellationToken ct = default) =>
        _adb.ListUsbDevicesAsync(ct);

    public Task<bool> ConfigureReverseTunnelAsync(string serial, int loopbackPort, CancellationToken ct = default) =>
        _adb.ConfigureReverseTunnelAsync(serial, loopbackPort, ct);

    public Task RemoveReverseTunnelAsync(string serial, int loopbackPort, CancellationToken ct = default) =>
        _adb.RemoveReverseTunnelAsync(serial, loopbackPort, ct);

    public Task<bool> TryLaunchAndroidAppAsync(string serial, string componentName, CancellationToken ct = default) =>
        _adb.TryLaunchAndroidAppAsync(serial, componentName, ct);

    public Task<bool> IsPackageInstalledAsync(string serial, string packageName, CancellationToken ct = default) =>
        _adb.IsPackageInstalledAsync(serial, packageName, ct);

    public Task<(bool Ok, string Message)> InstallApkAsync(string serial, string apkPath, CancellationToken ct = default) =>
        _adb.InstallApkAsync(serial, apkPath, ct);

    public void StartMonitoring()
    {
        if (_pollCts is not null || _disposed) return;

        _pollCts = new CancellationTokenSource();
        TryStartWmiWatcher();
        _pollTask = Task.Run(() => PollLoopAsync(_pollCts.Token));
        _logger.Info("USB", "Started physical USB device monitoring (WMI + ADB poll).");
    }

    public void StopMonitoring()
    {
        try
        {
            _pollCts?.Cancel();
            _watcher?.Stop();
            _watcher?.Dispose();
            _watcher = null;
            _pollCts?.Dispose();
            _pollCts = null;
        }
        catch (Exception ex)
        {
            _logger.Debug("USB", $"StopMonitoring cleanup note: {ex.Message}");
        }
    }

    private void TryStartWmiWatcher()
    {
        try
        {
            var query = new WqlEventQuery("SELECT * FROM Win32_DeviceChangeEvent WHERE EventType = 2 OR EventType = 3");
            _watcher = new ManagementEventWatcher(query);
            _watcher.EventArrived += (_, _) =>
            {
                if (_pollCts is { IsCancellationRequested: false })
                    _ = TriggerImmediateScanAsync(_pollCts.Token);
            };
            _watcher.Start();
        }
        catch (Exception ex)
        {
            _logger.Debug("USB", $"WMI device event watcher unavailable, continuing with poll loop: {ex.Message}");
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            // Skip spawning adb.exe when an active zero-ADB USB Tethering session is already streaming.
            if (ShouldPollAdb?.Invoke() != false)
                await TriggerImmediateScanAsync(ct).ConfigureAwait(false);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10.0), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task TriggerImmediateScanAsync(CancellationToken ct)
    {
        try
        {
            var devices = await _adb.ListUsbDevicesAsync(ct).ConfigureAwait(false);
            var signature = string.Join("|", devices.Select(d => $"{d.MaskedSerial}:{d.State}:{d.Model}"));
            if (!string.Equals(signature, _lastSignature, StringComparison.Ordinal))
            {
                _lastSignature = signature;
                DevicesChanged?.Invoke(devices);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.Debug("USB", $"USB scan error: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopMonitoring();
    }
}
