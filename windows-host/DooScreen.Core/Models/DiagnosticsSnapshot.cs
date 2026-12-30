namespace DooScreen.Core.Models;

/// <summary>
/// Live diagnostics snapshot. Unavailable metrics remain null and are displayed as "Unavailable" — never fabricated.
/// </summary>
public sealed record DiagnosticsSnapshot(
    string? Resolution,
    double? CurrentFps,
    double? BitrateMbps,
    string? EncoderName,
    bool? IsHardwareEncoder,
    string? DecoderName,
    double? UsbThroughputMbps,
    long? FramesSent,
    long? FramesDropped,
    double? EncodeLatencyMs,
    double? RoundTripLatencyMs,
    double? CpuUsagePercent,
    double? MemoryUsageMb,
    int? QueueDepth,
    DateTimeOffset CapturedAt)
{
    public static DiagnosticsSnapshot Empty { get; } = new(
        Resolution: null,
        CurrentFps: null,
        BitrateMbps: null,
        EncoderName: null,
        IsHardwareEncoder: null,
        DecoderName: null,
        UsbThroughputMbps: null,
        FramesSent: null,
        FramesDropped: null,
        EncodeLatencyMs: null,
        RoundTripLatencyMs: null,
        CpuUsagePercent: null,
        MemoryUsageMb: null,
        QueueDepth: null,
        CapturedAt: DateTimeOffset.UtcNow);
}
