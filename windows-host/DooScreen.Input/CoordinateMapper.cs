using DooScreen.Core.Models;

namespace DooScreen.Input;

public readonly record struct VirtualDesktopPoint(int PixelX, int PixelY, int NormalizedAbsoluteX, int NormalizedAbsoluteY);

/// <summary>
/// Pure coordinate mapper converting normalized Android touch coordinates [0..1]
/// strictly into the target virtual monitor's bounding rectangle.
/// </summary>
public static class CoordinateMapper
{
    public static VirtualDesktopPoint? MapTouchToMonitor(
        double normalizedX,
        double normalizedY,
        MonitorDescriptor monitor,
        int clientViewWidth,
        int clientViewHeight,
        ScaleMode scaleMode,
        int virtualDesktopLeft,
        int virtualDesktopTop,
        int virtualDesktopWidth,
        int virtualDesktopHeight)
    {
        if (double.IsNaN(normalizedX) || double.IsNaN(normalizedY) ||
            monitor.Width <= 0 || monitor.Height <= 0 ||
            virtualDesktopWidth <= 1 || virtualDesktopHeight <= 1)
            return null;

        double nx = Math.Clamp(normalizedX, 0.0, 1.0);
        double ny = Math.Clamp(normalizedY, 0.0, 1.0);

        double monitorU = nx;
        double monitorV = ny;

        if (clientViewWidth > 0 && clientViewHeight > 0)
        {
            double viewAspect = (double)clientViewWidth / clientViewHeight;
            double monAspect = (double)monitor.Width / monitor.Height;

            if (scaleMode == ScaleMode.Fit)
            {
                if (viewAspect > monAspect)
                {
                    // Pillarbox left/right black bars.
                    double contentRatio = monAspect / viewAspect;
                    double bar = (1.0 - contentRatio) * 0.5;
                    if (nx < bar || nx > 1.0 - bar) return null;
                    monitorU = (nx - bar) / contentRatio;
                }
                else if (viewAspect < monAspect)
                {
                    // Letterbox top/bottom black bars.
                    double contentRatio = viewAspect / monAspect;
                    double bar = (1.0 - contentRatio) * 0.5;
                    if (ny < bar || ny > 1.0 - bar) return null;
                    monitorV = (ny - bar) / contentRatio;
                }
            }
            else // ScaleMode.Fill (uniform center crop)
            {
                if (viewAspect > monAspect)
                {
                    double visibleV = monAspect / viewAspect;
                    double offset = (1.0 - visibleV) * 0.5;
                    monitorV = offset + ny * visibleV;
                }
                else if (viewAspect < monAspect)
                {
                    double visibleU = viewAspect / monAspect;
                    double offset = (1.0 - visibleU) * 0.5;
                    monitorU = offset + nx * visibleU;
                }
            }
        }

        monitorU = Math.Clamp(monitorU, 0.0, 1.0);
        monitorV = Math.Clamp(monitorV, 0.0, 1.0);

        int px = monitor.Left + (int)Math.Round(monitorU * Math.Max(0, monitor.Width - 1));
        int py = monitor.Top + (int)Math.Round(monitorV * Math.Max(0, monitor.Height - 1));

        // Clamp strictly inside the virtual monitor rectangle.
        px = Math.Clamp(px, monitor.Left, monitor.Left + monitor.Width - 1);
        py = Math.Clamp(py, monitor.Top, monitor.Top + monitor.Height - 1);

        int absX = (int)Math.Clamp(Math.Round(((double)(px - virtualDesktopLeft) * 65535.0) / Math.Max(1, virtualDesktopWidth - 1)), 0, 65535);
        int absY = (int)Math.Clamp(Math.Round(((double)(py - virtualDesktopTop) * 65535.0) / Math.Max(1, virtualDesktopHeight - 1)), 0, 65535);

        return new VirtualDesktopPoint(px, py, absX, absY);
    }
}
