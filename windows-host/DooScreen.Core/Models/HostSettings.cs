namespace DooScreen.Core.Models;

public sealed class HostSettings
{
    public QualityProfile QualityProfile { get; set; } = QualityProfile.Balanced;
    public DisplayZoomPreset DisplayZoom { get; set; } = DisplayZoomPreset.ExtraLarge;
    public int CustomWidth { get; set; } = 1070;
    public int CustomHeight { get; set; } = 480;
    public int CustomFps { get; set; } = 60;
    public int TargetFpsCap { get; set; } = 60;
    public int LoopbackPort { get; set; } = Protocol.ProtocolConstants.DefaultLoopbackPort;
    public ScaleMode ScaleMode { get; set; } = ScaleMode.Fit;
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    public DisplayPosition PhonePosition { get; set; } = DisplayPosition.Right;
    public PhoneOrientation PhoneOrientation { get; set; } = PhoneOrientation.Auto;
    public CursorMode CursorMode { get; set; } = CursorMode.Normal;
    public bool AutoConfigureForPhone { get; set; } = true;
    public bool AutoExtendOnUsbConnect { get; set; } = true;
    public bool AutoRescueWindowsOnDisconnect { get; set; } = true;
    public bool SyncWithLaptopPower { get; set; } = true;
    public bool SeparatePhoneTaskbar { get; set; } = false;
    public bool ShowTaskbarOnPhone { get; set; } = false;
    public bool ImmersiveFullScreenOnPhone { get; set; } = true;
    public bool AutoConnectOnUsb { get; set; } = true;
    public bool AutoLaunchAndroidApp { get; set; } = false;
    public bool LaunchAtWindowsStartup { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = false;
    public bool EnableInputForwarding { get; set; } = false;
    public bool EnableKeyboardForwarding { get; set; } = false;
    public string? CustomAdbPath { get; set; }
    public bool HasAcknowledgedUsbDisclosure { get; set; } = false;

    public HostSettings Clone() => (HostSettings)MemberwiseClone();
}
