namespace DooScreen.Core.Models;

public sealed record UsbDeviceInfo(
    string Serial,
    string MaskedSerial,
    string State,
    string? Model,
    string? DeviceName,
    string? Product,
    string? TransportId,
    bool IsUsbPhysical,
    bool IsAuthorized)
{
    public string FriendlyLabel =>
        !string.IsNullOrWhiteSpace(Model) ? Model.Replace('_', ' ') :
        !string.IsNullOrWhiteSpace(DeviceName) ? DeviceName :
        $"Android Device ({MaskedSerial})";
}

public sealed record MonitorDescriptor(
    string DeviceName,
    string FriendlyName,
    string AdapterDescription,
    string AdapterId,
    int Left,
    int Top,
    int Width,
    int Height,
    int RefreshRateHz,
    double DpiScale,
    bool IsPrimary,
    bool IsActive,
    bool IsVirtualAdapter,
    string? VirtualProviderName);

public sealed record VirtualAdapterStatus(
    DriverState DriverState,
    string ProviderName,
    string AdapterName,
    string? DriverVersion,
    string? InfPath,
    string? SignatureStatus,
    bool IsMicrosoftSigned,
    bool ControlPipeAvailable,
    string Details);

public sealed record DisplayTopologySnapshot(
    IReadOnlyList<MonitorDescriptor> Monitors,
    VirtualAdapterStatus DriverStatus,
    VirtualMonitorState VirtualMonitorState,
    MonitorDescriptor? TargetVirtualMonitor,
    string Summary,
    string? BlockingReason);

public sealed record ConnectedClientInfo(
    string DeviceName,
    string Manufacturer,
    string Model,
    string OsVersion,
    string Architecture,
    string UsbMode,
    int ScreenWidth,
    int ScreenHeight,
    double RefreshRateHz,
    int DensityDpi,
    string[] HardwareCodecs);
