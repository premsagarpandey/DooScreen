using DooScreen.Core.Models;

namespace DooScreen.Core.Services;

public sealed record PhoneDisplayRecommendation(
    double EstimatedDiagonalInches,
    string DeviceCategory,
    DisplayZoomPreset RecommendedZoom,
    int TargetWidth,
    int TargetHeight,
    int TargetFps,
    int TargetBitrateBps,
    int RecommendedDpiPercent,
    string Explanation);

public sealed record DiagnosticCheckItem(
    string Title,
    string Status, // PASS, WARN, FAIL, INFO
    string Detail,
    string? FixHint);

/// <summary>
/// Universal auto-calibrator that inspects ANY connected Android phone or tablet's
/// physical pixels, aspect ratio, density DPI, and refresh rate, then picks a readable,
/// zero-black-bar resolution and bitrate automatically.
/// </summary>
public static class DeviceProfileCalculator
{
    public static double EstimateDiagonalInches(int widthPx, int heightPx, int densityDpi)
    {
        if (widthPx <= 0 || heightPx <= 0 || densityDpi < 80) return 6.5;
        double wIn = (double)widthPx / densityDpi;
        double hIn = (double)heightPx / densityDpi;
        return Math.Round(Math.Sqrt(wIn * wIn + hIn * hIn), 2);
    }

    public static DisplayZoomPreset RecommendZoomForDiagonal(double diagonalInches) => diagonalInches switch
    {
        <= 6.4 => DisplayZoomPreset.SuperLarge,
        <= 7.2 => DisplayZoomPreset.ExtraLarge,
        <= 8.8 => DisplayZoomPreset.Large,
        <= 10.8 => DisplayZoomPreset.Medium,
        _ => DisplayZoomPreset.NativeSharp
    };

    public static double GetScaleDivisor(DisplayZoomPreset preset, double diagonalInches)
    {
        var effective = preset == DisplayZoomPreset.Auto ? RecommendZoomForDiagonal(diagonalInches) : preset;
        return effective switch
        {
            DisplayZoomPreset.SuperLarge => 2.50,
            DisplayZoomPreset.ExtraLarge => 2.25,
            DisplayZoomPreset.Large => 2.00,
            DisplayZoomPreset.Medium => 1.50,
            _ => 1.00
        };
    }

    public static (int Width, int Height) ComputeZoomedResolution(
        int nativeWidthPx,
        int nativeHeightPx,
        int densityDpi,
        DisplayZoomPreset preset)
    {
        int landW = Math.Max(nativeWidthPx, nativeHeightPx);
        int landH = Math.Min(nativeWidthPx, nativeHeightPx);
        if (landW < 640 || landH < 360)
            return (1280, 720);

        double diag = EstimateDiagonalInches(landW, landH, densityDpi);
        double divisor = GetScaleDivisor(preset, diag);

        int w = (int)Math.Round(landW / divisor);
        int h = (int)Math.Round(landH / divisor);

        // Keep safe practical bounds and strictly even dimensions for H.264 NV12.
        w = Math.Clamp(w, 800, 3840) & ~1;
        h = Math.Clamp(h, 360, 2160) & ~1;
        return (w, h);
    }

    public static PhoneDisplayRecommendation BuildRecommendation(
        ConnectedClientInfo client,
        DisplayZoomPreset requestedZoom,
        bool hasHardwareEncoder)
    {
        double diag = EstimateDiagonalInches(client.ScreenWidth, client.ScreenHeight, client.DensityDpi);
        string category = diag < 7.2 ? "Smartphone" : diag < 10.0 ? "Mini Tablet / Foldable" : "Tablet";
        var effectiveZoom = requestedZoom == DisplayZoomPreset.Auto
            ? RecommendZoomForDiagonal(diag)
            : requestedZoom;

        var (w, h) = ComputeZoomedResolution(client.ScreenWidth, client.ScreenHeight, client.DensityDpi, effectiveZoom);
        int targetFps = hasHardwareEncoder ? Math.Min(60, Math.Max(30, (int)Math.Round(client.RefreshRateHz))) : 30;
        if (targetFps >= 50) targetFps = 60; else targetFps = 30;

        long pixels = (long)w * h;
        // Power-smart bitrates tuned for USB 2.0 efficiency, low phone decode power, and crisp text.
        int bitrate = pixels >= 2_000_000 ? 8_500_000
            : pixels >= 900_000 ? 5_500_000
            : 3_500_000;

        string explanation = $"{client.Manufacturer} {client.Model} ({category}, ~{diag:F1}\" est.) — using {w}×{h}@{targetFps}Hz ({effectiveZoom}) to match exact screen ratio with comfortable readable text.";
        return new PhoneDisplayRecommendation(diag, category, effectiveZoom, w, h, targetFps, bitrate, 100, explanation);
    }

    public static string GetFriendlyZoomLabel(DisplayZoomPreset preset) => preset switch
    {
        DisplayZoomPreset.Auto => "Auto (Best for phone size)",
        DisplayZoomPreset.SuperLarge => "Super Large (~2.5× bigger text)",
        DisplayZoomPreset.ExtraLarge => "Extra Large (~2.25× bigger text)",
        DisplayZoomPreset.Large => "Large (~2.0× bigger text)",
        DisplayZoomPreset.Medium => "Medium (~1.5× sharper)",
        DisplayZoomPreset.NativeSharp => "Sharp Native (1:1 pixels, small text)",
        _ => preset.ToString()
    };

    /// <summary>
    /// Selects the best real advertised driver mode for ANY Android phone or tablet by
    /// minimizing aspect-ratio distortion first, then matching target readability pixels and refresh rate.
    /// </summary>
    public static (int Width, int Height, int RefreshRateHz)? SelectBestAdvertisedMode(
        IReadOnlyList<(int Width, int Height, int RefreshRateHz)> advertisedModes,
        int phoneNativeWidth,
        int phoneNativeHeight,
        int targetWidth,
        int targetHeight,
        int preferredFps)
    {
        if (advertisedModes.Count == 0 || phoneNativeWidth <= 0 || phoneNativeHeight <= 0)
            return null;

        double phoneAspect = (double)Math.Max(phoneNativeWidth, phoneNativeHeight) / Math.Min(phoneNativeWidth, phoneNativeHeight);
        double targetPixels = (double)Math.Max(640, targetWidth) * Math.Max(360, targetHeight);

        return advertisedModes
            .OrderBy(m =>
            {
                double modeAspect = (double)m.Width / m.Height;
                double aspectError = Math.Abs(modeAspect - phoneAspect);
                double pixelDiff = Math.Abs(Math.Log(((double)m.Width * m.Height) / targetPixels));
                double fpsPenalty = m.RefreshRateHz == preferredFps ? 0.0 : (m.RefreshRateHz >= preferredFps ? 0.15 : 0.45);
                // Strongly favor matching the phone's physical screen ratio to avoid black bars on any Android brand.
                return aspectError * 12.0 + pixelDiff * 1.4 + fpsPenalty;
            })
            .First();
    }
}
