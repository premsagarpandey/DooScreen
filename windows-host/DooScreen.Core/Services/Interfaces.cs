using DooScreen.Core.Models;
using DooScreen.Core.Protocol;

namespace DooScreen.Core.Services;

public interface IVirtualDisplayProvider
{
    string ProviderName { get; }
    Task<VirtualAdapterStatus> GetStatusAsync(CancellationToken ct = default);
    Task<bool> EnsureVirtualMonitorAsync(int width, int height, int refreshRateHz, CancellationToken ct = default);
    Task ReleaseVirtualMonitorAsync(CancellationToken ct = default);
}

public interface IDisplayTopologyService
{
    DisplayTopologySnapshot InspectTopology();
    bool TrySetMonitorResolution(string deviceName, int width, int height, int refreshRateHz, out string? error);
    bool TrySetMonitorDpiScale(string deviceName, int desiredPercent);
    bool TrySetMonitorPosition(string deviceName, DisplayPosition position, out string? error);
    IReadOnlyList<(int Width, int Height, int RefreshRateHz)> GetAvailableModes(string deviceName);
    bool IsExtendedDisplayValid(DisplayTopologySnapshot snapshot, out MonitorDescriptor? virtualMonitor, out string? reason);
}

public interface IUsbDeviceMonitor : IDisposable
{
    event Action<IReadOnlyList<UsbDeviceInfo>>? DevicesChanged;
    string? ResolveAdbPath();
    Task<IReadOnlyList<UsbDeviceInfo>> ScanDevicesAsync(CancellationToken ct = default);
    void StartMonitoring();
    void StopMonitoring();
    Task<bool> ConfigureReverseTunnelAsync(string serial, int loopbackPort, CancellationToken ct = default);
    Task RemoveReverseTunnelAsync(string serial, int loopbackPort, CancellationToken ct = default);
    Task<bool> TryLaunchAndroidAppAsync(string serial, string componentName, CancellationToken ct = default);
    Task<bool> IsPackageInstalledAsync(string serial, string packageName, CancellationToken ct = default);
    Task<(bool Ok, string Message)> InstallApkAsync(string serial, string apkPath, CancellationToken ct = default);
}

public interface IInputInjector
{
    void ApplyInputEvent(InputEventMessage inputEvent, MonitorDescriptor targetMonitor, ScaleMode scaleMode, bool isEnabled, bool keyboardEnabled);
}
