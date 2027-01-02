namespace DooScreen.Core.Models;

public enum ConnectionState
{
    Disconnected,
    SearchingUsb,
    Unauthorized,
    SettingUpTunnel,
    WaitingForClient,
    Handshaking,
    Connected,
    Streaming,
    Reconnecting,
    Error
}

public enum DriverState
{
    Unknown,
    NotInstalled,
    InstalledUnsignedOrUntrusted,
    InstalledNeedsConfiguration,
    Ready
}

public enum VirtualMonitorState
{
    None,
    Inactive,
    DuplicateModeBlocked,
    ExtendedActive
}

public enum QualityProfile
{
    Auto,
    Performance,
    Balanced,
    HighQuality
}

public enum ScaleMode
{
    Fit,
    Fill
}

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public enum DisplayPosition
{
    Left = 0,
    Right = 1,
    Top = 2,
    Bottom = 3
}

public enum PhoneOrientation
{
    Auto,
    Landscape,
    ReverseLandscape
}

public enum CursorMode
{
    Normal,
    Large,
    Highlight
}

/// <summary>
/// Practical readability/zoom levels preserving the connected phone's exact aspect ratio (zero black bars).
/// </summary>
public enum DisplayZoomPreset
{
    Auto,
    SuperLarge,   // ~2.5x bigger UI (e.g. 960x430 for 2408x1080 phone)
    ExtraLarge,   // ~2.25x bigger UI (e.g. 1070x480)
    Large,        // ~2.0x bigger UI (e.g. 1204x540)
    Medium,       // ~1.5x bigger UI (e.g. 1600x718)
    NativeSharp   // 1:1 native resolution (e.g. 2408x1080)
}

public sealed record QualityPreset(
    QualityProfile Profile,
    string DisplayName,
    int TargetWidth,
    int TargetHeight,
    int TargetFps,
    int TargetBitrateBps,
    int MinBitrateBps,
    int MaxBitrateBps,
    string Description)
{
    public static QualityPreset ForProfile(QualityProfile profile) => profile switch
    {
        QualityProfile.Performance => new(
            QualityProfile.Performance,
            "Performance",
            1280, 720, 30,
            2_500_000, 1_200_000, 4_000_000,
            "Lowest latency and minimal USB 2.0 load."),
        QualityProfile.Balanced => new(
            QualityProfile.Balanced,
            "Balanced",
            1280, 720, 60,
            6_000_000, 2_500_000, 10_000_000,
            "Recommended crisp 720p60 smooth extended display over USB 2.0."),
        QualityProfile.HighQuality => new(
            QualityProfile.HighQuality,
            "High Quality",
            1920, 1080, 60,
            10_000_000, 5_000_000, 14_000_000,
            "Full 1080p60 resolution where USB bandwidth and encoder allow."),
        _ => new(
            QualityProfile.Auto,
            "Auto",
            1280, 720, 60,
            6_000_000, 2_000_000, 12_000_000,
            "Adapts bitrate and frame rate dynamically to measured throughput.")
    };
}
