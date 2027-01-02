using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DooScreen.Core.Models;
using DooScreen.Core.Services;

namespace DooScreen.DisplayDriver;

/// <summary>
/// Safely rescues stranded windows from virtual extended displays back to the primary laptop monitor
/// when USB disconnects (or when user clicks "Bring All Windows to Laptop"), and toggles Windows
/// Extend/Internal topology safely without touching any real HDMI/DP external monitor.
/// </summary>
public sealed class WindowRescueService
{
    private readonly OfflineLogger _logger;

    public WindowRescueService(OfflineLogger logger) => _logger = logger;

    public int RescueWindowsToPrimary(IReadOnlyList<MonitorDescriptor> monitors)
    {
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        if (primary is null) return 0;

        var virtualMonitors = monitors.Where(m => m.IsVirtualAdapter && !m.IsPrimary && m.IsActive).ToList();
        if (virtualMonitors.Count == 0) return 0;

        // Compute logical work area of primary monitor via MonitorFromPoint/MONITORINFO so DPI scaling matches accurately.
        int pLeft = primary.Left;
        int pTop = primary.Top;
        int pRight = primary.Left + primary.Width;
        int pBottom = primary.Top + primary.Height;

        IntPtr hPrimary = MonitorFromPoint(new POINT { X = primary.Left + 10, Y = primary.Top + 10 }, 2);
        if (hPrimary != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfoW(hPrimary, ref mi))
            {
                pLeft = mi.rcWork.Left;
                pTop = mi.rcWork.Top;
                pRight = mi.rcWork.Right;
                pBottom = mi.rcWork.Bottom;
            }
        }

        int pWidth = Math.Max(400, pRight - pLeft);
        int pHeight = Math.Max(300, pBottom - pTop);
        int movedCount = 0;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;

            var clsSb = new StringBuilder(128);
            GetClassNameW(hwnd, clsSb, clsSb.Capacity);
            string cls = clsSb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
                return true;

            var titleSb = new StringBuilder(256);
            if (GetWindowTextW(hwnd, titleSb, titleSb.Capacity) <= 0) return true;

            if (!GetWindowRect(hwnd, out var rect)) return true;
            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w < 80 || h < 50) return true;

            int cx = rect.Left + w / 2;
            int cy = rect.Top + h / 2;

            bool isOnVirtual = virtualMonitors.Any(vm =>
                cx >= vm.Left && cx < vm.Left + vm.Width &&
                cy >= vm.Top && cy < vm.Top + vm.Height);

            // Also catch windows straddling any edge (Left, Right, Top, or Bottom) into a virtual display.
            if (!isOnVirtual)
            {
                isOnVirtual = virtualMonitors.Any(vm =>
                    rect.Left < vm.Left + vm.Width - 20 &&
                    rect.Right > vm.Left + 20 &&
                    rect.Top < vm.Top + vm.Height - 20 &&
                    rect.Bottom > vm.Top + 20 &&
                    (cx < pLeft || cx >= pRight || cy < pTop || cy >= pBottom));
            }

            if (!isOnVirtual) return true;

            bool wasMaximized = IsZoomed(hwnd);
            if (wasMaximized)
                ShowWindow(hwnd, SW_RESTORE);

            int newW = Math.Clamp(w, 300, pWidth - 40);
            int newH = Math.Clamp(h, 200, pHeight - 40);
            int offset = (movedCount % 6) * 28;
            int newX = pLeft + 40 + offset;
            int newY = pTop + 40 + offset;

            SetWindowPos(hwnd, IntPtr.Zero, newX, newY, newW, newH, SWP_NOZORDER | SWP_NOACTIVATE);
            if (wasMaximized)
                ShowWindow(hwnd, SW_MAXIMIZE);

            movedCount++;
            return true;
        }, IntPtr.Zero);

        if (movedCount > 0)
            _logger.Info("WindowRescue", $"Moved {movedCount} window(s) from virtual display back to primary laptop screen.");
        return movedCount;
    }

    public bool SwitchToInternalIfNoPhysicalExternal(IReadOnlyList<MonitorDescriptor> monitors)
    {
        bool hasActiveVirtual = monitors.Any(m => m.IsVirtualAdapter && !m.IsPrimary && m.IsActive);
        if (!hasActiveVirtual)
            return false;

        bool hasRealExternal = monitors.Any(m => !m.IsPrimary && !m.IsVirtualAdapter && m.IsActive);
        if (hasRealExternal)
        {
            _logger.Info("Display", "Kept Extend mode because a physical external monitor is attached.");
            return false;
        }

        return RunDisplaySwitch("/internal");
    }

    public bool SwitchToExtend() => RunDisplaySwitch("/extend");

    private bool RunDisplaySwitch(string arg)
    {
        try
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DisplaySwitch.exe");
            if (!File.Exists(exe)) exe = "DisplaySwitch.exe";

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arg,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            proc?.WaitForExit(3000);
            _logger.Info("Display", $"Executed DisplaySwitch.exe {arg}.");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warning("Display", $"DisplaySwitch {arg} failed: {ex.Message}");
            return false;
        }
    }

    #region Win32 Interop
    private const int SW_RESTORE = 9;
    private const int SW_MAXIMIZE = 3;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
    #endregion
}
