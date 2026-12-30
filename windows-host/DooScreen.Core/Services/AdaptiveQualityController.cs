using DooScreen.Core.Models;

namespace DooScreen.Core.Services;

/// <summary>
/// Adjusts H.264 target bitrate and frame rate in response to bounded queue pressure and drop rate.
/// Pure logic so it can be deterministically unit-tested.
/// </summary>
public sealed class AdaptiveQualityController
{
    public int MinBitrateBps { get; }
    public int MaxBitrateBps { get; }
    public int MaxFps { get; }
    public int MinFps { get; }

    public int CurrentBitrateBps { get; private set; }
    public int CurrentFps { get; private set; }
    public bool RequestKeyframe { get; private set; }

    private int _stableIntervals;

    public AdaptiveQualityController(QualityPreset preset, int minFps = 20)
    {
        MinBitrateBps = preset.MinBitrateBps;
        MaxBitrateBps = preset.MaxBitrateBps;
        CurrentBitrateBps = Math.Clamp(preset.TargetBitrateBps, MinBitrateBps, MaxBitrateBps);
        MaxFps = Math.Max(minFps, preset.TargetFps);
        MinFps = minFps;
        CurrentFps = preset.TargetFps;
    }

    public void Update(int queueDepth, int queueCapacity, double dropRateRatio, double encodeLatencyMs)
    {
        double pressure = queueCapacity > 0 ? (double)queueDepth / queueCapacity : 0.0;
        RequestKeyframe = false;

        if (pressure >= 0.75 || dropRateRatio >= 0.10 || encodeLatencyMs > 55.0)
        {
            _stableIntervals = 0;
            int reduced = (int)(CurrentBitrateBps * 0.78);
            CurrentBitrateBps = Math.Max(MinBitrateBps, reduced);

            if (dropRateRatio >= 0.20 || pressure >= 0.90)
            {
                CurrentFps = Math.Max(MinFps, CurrentFps - 5);
                RequestKeyframe = true;
            }
            return;
        }

        if (pressure <= 0.20 && dropRateRatio <= 0.01 && encodeLatencyMs < 24.0)
        {
            _stableIntervals++;
            if (_stableIntervals >= 3)
            {
                _stableIntervals = 0;
                int increased = (int)(CurrentBitrateBps * 1.12);
                CurrentBitrateBps = Math.Min(MaxBitrateBps, increased);
                if (CurrentFps < MaxFps)
                    CurrentFps = Math.Min(MaxFps, CurrentFps + 5);
            }
        }
        else
        {
            _stableIntervals = 0;
        }
    }

    public void Reset(QualityPreset preset)
    {
        CurrentBitrateBps = Math.Clamp(preset.TargetBitrateBps, MinBitrateBps, MaxBitrateBps);
        CurrentFps = Math.Clamp(preset.TargetFps, MinFps, MaxFps);
        _stableIntervals = 0;
        RequestKeyframe = true;
    }
}
