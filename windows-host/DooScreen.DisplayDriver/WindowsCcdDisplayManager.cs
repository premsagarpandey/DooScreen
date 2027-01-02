using System.Management;
using System.Runtime.InteropServices;
using DooScreen.Core.Models;
using DooScreen.Core.Services;

namespace DooScreen.DisplayDriver;

/// <summary>
/// Real Win32 display enumerator and mode manager built on EnumDisplayDevicesW,
/// EnumDisplaySettingsW, ChangeDisplaySettingsExW, and MonitorFromPoint/GetDpiForMonitor.
/// Enforces the anti-mirror invariant: primary displays and Duplicate/Clone topologies are rejected.
/// </summary>
public sealed class WindowsCcdDisplayManager : IDisplayTopologyService
{
    private readonly IVirtualDisplayProvider _provider;
    private readonly OfflineLogger _logger;

    private static readonly (string Pattern, string ProviderName)[] KnownVirtualAdapters =
    {
        ("Virtual Display Driver", "VirtualDrivers MttVDD"),
        ("MttVDD", "VirtualDrivers MttVDD"),
        ("IddSampleDriver", "Microsoft IddSampleDriver"),
        ("Indirect Display", "Windows Indirect Display"),
        ("Parsec Virtual Display", "Parsec Virtual Display"),
        ("SudoVDA", "SudoMaker SudoVDA"),
        ("DooScreen", "DooScreen IDD")
    };

    public WindowsCcdDisplayManager(IVirtualDisplayProvider provider, OfflineLogger logger)
    {
        _provider = provider;
        _logger = logger;
    }

    public DisplayTopologySnapshot InspectTopology()
    {
        var monitors = EnumerateActiveMonitors();
        VirtualAdapterStatus driverStatus;
        try
        {
            driverStatus = _provider.GetStatusAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.Debug("Display", $"Provider status check failed: {ex.Message}");
            driverStatus = new VirtualAdapterStatus(
                DriverState.Unknown, _provider.ProviderName, "Unknown",
                null, null, null, false, false, ex.Message);
        }

        return EvaluateTopology(monitors, driverStatus);
    }

    /// <summary>
    /// Pure evaluation logic (unit-testable without real monitors attached).
    /// Enforces DooScreen's strict anti-mirror invariant.
    /// </summary>
    public static DisplayTopologySnapshot EvaluateTopology(
        IReadOnlyList<MonitorDescriptor> monitors,
        VirtualAdapterStatus driverStatus)
    {
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        var virtualMonitors = monitors.Where(m => m.IsVirtualAdapter && m.IsActive).ToList();

        if (driverStatus.DriverState == DriverState.NotInstalled && virtualMonitors.Count == 0)
        {
            return new DisplayTopologySnapshot(
                monitors,
                driverStatus,
                VirtualMonitorState.None,
                null,
                "No virtual display driver installed.",
                "Install a legitimate Windows Indirect Display Driver (see Driver Setup) to create an independent extended monitor. Mirroring is disabled.");
        }

        if (virtualMonitors.Count == 0)
        {
            return new DisplayTopologySnapshot(
                monitors,
                driverStatus,
                VirtualMonitorState.Inactive,
                null,
                "Virtual display driver detected, but no virtual monitor is active.",
                "Start/enable the virtual display and set Windows Display Mode to Extend (Win + P → Extend).");
        }

        // Anti-mirror check: reject if virtual display shares origin with primary (Duplicate/Clone) or is itself primary.
        var extendedCandidate = virtualMonitors.FirstOrDefault(vm =>
            !vm.IsPrimary &&
            (primary is null || !(vm.Left == primary.Left && vm.Top == primary.Top)));

        if (extendedCandidate is null)
        {
            return new DisplayTopologySnapshot(
                monitors,
                driverStatus,
                VirtualMonitorState.DuplicateModeBlocked,
                null,
                "Virtual display is in Duplicate/Clone or Primary mode (blocked).",
                "Press Win + P and choose 'Extend' so your phone becomes an independent secondary desktop, not a mirror.");
        }

        return new DisplayTopologySnapshot(
            monitors,
            driverStatus,
            VirtualMonitorState.ExtendedActive,
            extendedCandidate,
            $"Extended display active on {extendedCandidate.DeviceName} ({extendedCandidate.Width}×{extendedCandidate.Height} @ {extendedCandidate.RefreshRateHz} Hz).",
            null);
    }

    public bool IsExtendedDisplayValid(DisplayTopologySnapshot snapshot, out MonitorDescriptor? virtualMonitor, out string? reason)
    {
        if (snapshot.VirtualMonitorState == VirtualMonitorState.ExtendedActive &&
            snapshot.TargetVirtualMonitor is { IsActive: true, IsPrimary: false } target)
        {
            virtualMonitor = target;
            reason = null;
            return true;
        }

        virtualMonitor = null;
        reason = snapshot.BlockingReason ?? "No active independent extended virtual display.";
        return false;
    }

    public bool TrySetMonitorResolution(string deviceName, int width, int height, int refreshRateHz, out string? error)
    {
        error = null;
        var topology = InspectTopology();
        var target = topology.Monitors.FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            error = $"Display {deviceName} not found.";
            return false;
        }
        if (target.IsPrimary || !target.IsVirtualAdapter)
        {
            error = "Refused resolution change: target is not an independent virtual display.";
            return false;
        }

        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsW(deviceName, ENUM_CURRENT_SETTINGS, ref dm))
        {
            error = $"EnumDisplaySettingsW failed for {deviceName}.";
            return false;
        }

        dm.dmPelsWidth = (uint)width;
        dm.dmPelsHeight = (uint)height;
        dm.dmDisplayFrequency = (uint)refreshRateHz;
        dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;

        int result = ChangeDisplaySettingsExW(deviceName, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY | CDS_GLOBAL, IntPtr.Zero);
        if (result == DISP_CHANGE_SUCCESSFUL)
        {
            _logger.Info("Display", $"Updated virtual display {deviceName} to {width}x{height}@{refreshRateHz}Hz.");
            return true;
        }

        error = $"ChangeDisplaySettingsExW returned {result} (mode {width}x{height}@{refreshRateHz}Hz may not be advertised by the driver).";
        _logger.Warning("Display", error);
        return false;
    }

    public static (int X, int Y) ComputeMonitorPosition(
        MonitorDescriptor primary,
        int targetWidth,
        int targetHeight,
        DisplayPosition position) => position switch
    {
        DisplayPosition.Left => (
            primary.Left - targetWidth,
            primary.Top + (primary.Height - targetHeight) / 2),
        DisplayPosition.Top => (
            primary.Left + (primary.Width - targetWidth) / 2,
            primary.Top - targetHeight),
        DisplayPosition.Bottom => (
            primary.Left + (primary.Width - targetWidth) / 2,
            primary.Top + primary.Height),
        _ => (
            primary.Left + primary.Width,
            primary.Top + (primary.Height - targetHeight) / 2)
    };

    public static DisplayPosition InferRelativePosition(MonitorDescriptor primary, MonitorDescriptor secondary)
    {
        double pCx = primary.Left + primary.Width * 0.5;
        double pCy = primary.Top + primary.Height * 0.5;
        double sCx = secondary.Left + secondary.Width * 0.5;
        double sCy = secondary.Top + secondary.Height * 0.5;

        double nx = (sCx - pCx) / Math.Max(1.0, (primary.Width + secondary.Width) * 0.5);
        double ny = (sCy - pCy) / Math.Max(1.0, (primary.Height + secondary.Height) * 0.5);

        if (Math.Abs(ny) > Math.Abs(nx))
            return ny < 0 ? DisplayPosition.Top : DisplayPosition.Bottom;
        return nx < 0 ? DisplayPosition.Left : DisplayPosition.Right;
    }

    public bool TrySetMonitorPosition(string deviceName, DisplayPosition position, out string? error)
    {
        error = null;
        var topology = InspectTopology();
        var primary = topology.Monitors.FirstOrDefault(m => m.IsPrimary);
        var target = topology.Monitors.FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
        if (primary is null || target is null)
        {
            error = "Could not find both laptop and phone displays.";
            return false;
        }
        if (target.IsPrimary || !target.IsVirtualAdapter)
        {
            error = "Refused position change: target is not the virtual display.";
            return false;
        }

        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsW(deviceName, ENUM_CURRENT_SETTINGS, ref dm))
        {
            error = $"Could not read current settings for {deviceName}.";
            return false;
        }

        var (targetX, targetY) = ComputeMonitorPosition(primary, (int)dm.dmPelsWidth, (int)dm.dmPelsHeight, position);

        if (dm.dmPositionX == targetX && dm.dmPositionY == targetY)
            return true;

        dm.dmPositionX = targetX;
        dm.dmPositionY = targetY;
        dm.dmFields = DM_POSITION;

        int stage = ChangeDisplaySettingsExW(deviceName, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY | CDS_NORESET, IntPtr.Zero);
        if (stage != DISP_CHANGE_SUCCESSFUL)
        {
            error = $"Windows returned code {stage} when moving {deviceName}.";
            _logger.Warning("Display", error);
            return false;
        }

        int commit = ChangeDisplaySettingsExApply(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        if (commit == DISP_CHANGE_SUCCESSFUL)
        {
            _logger.Info("Display", $"Moved virtual display {deviceName} to {position} of primary ({targetX},{targetY}).");
            return true;
        }

        error = $"Windows could not apply the new display position (code {commit}).";
        _logger.Warning("Display", error);
        return false;
    }

    public IReadOnlyList<(int Width, int Height, int RefreshRateHz)> GetAvailableModes(string deviceName)
    {
        var seen = new HashSet<(int, int, int)>();
        var list = new List<(int, int, int)>();
        for (int idx = 0; idx < 512; idx++)
        {
            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!EnumDisplaySettingsW(deviceName, idx, ref dm))
                break;
            int w = (int)dm.dmPelsWidth;
            int h = (int)dm.dmPelsHeight;
            int hz = (int)dm.dmDisplayFrequency;
            if (w >= 640 && h >= 360 && w > h && hz >= 30 && seen.Add((w, h, hz)))
                list.Add((w, h, hz));
        }
        return list;
    }

    public bool TrySetMonitorDpiScale(string deviceName, int desiredPercent)
    {
        try
        {
            var topology = InspectTopology();
            var target = topology.Monitors.FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
            if (target is null || target.IsPrimary || !target.IsVirtualAdapter)
                return false;

            int[] vals = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };
            int targetIdx = Array.IndexOf(vals, desiredPercent);
            if (targetIdx < 0) return false;

            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint numP, out uint numM) != 0)
                return false;

            var paths = new DISPLAYCONFIG_PATH_INFO[numP];
            var modes = new DISPLAYCONFIG_MODE_INFO[numM];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref numP, paths, ref numM, modes, IntPtr.Zero) != 0)
                return false;

            for (int i = 0; i < numP; i++)
            {
                var sn = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    type = 1,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                    adapterId = paths[i].sourceInfo.adapterId,
                    id = paths[i].sourceInfo.id
                };
                if (DisplayConfigGetDeviceInfo(ref sn) != 0) continue;
                if (!string.Equals(sn.viewGdiDeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) continue;

                var dg = new DISPLAYCONFIG_SOURCE_DPI_SCALE_GET
                {
                    type = -3,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DPI_SCALE_GET>(),
                    adapterId = paths[i].sourceInfo.adapterId,
                    id = paths[i].sourceInfo.id
                };
                if (DisplayConfigGetDeviceInfo(ref dg) != 0) return false;

                int recIdx = -dg.minScaleRel;
                int rel = Math.Clamp(targetIdx - recIdx, dg.minScaleRel, dg.maxScaleRel);
                var ds = new DISPLAYCONFIG_SOURCE_DPI_SCALE_SET
                {
                    type = -4,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DPI_SCALE_SET>(),
                    adapterId = paths[i].sourceInfo.adapterId,
                    id = paths[i].sourceInfo.id,
                    scaleRel = rel
                };
                int hr = DisplayConfigSetDeviceInfo(ref ds);
                if (hr == 0)
                    _logger.Info("Display", $"Set DPI scale on {deviceName} to {vals[Math.Clamp(recIdx + rel, 0, vals.Length - 1)]}%.");
                return hr == 0;
            }
        }
        catch (Exception ex)
        {
            _logger.Debug("Display", $"TrySetMonitorDpiScale failed: {ex.Message}");
        }
        return false;
    }

    public static IReadOnlyList<MonitorDescriptor> EnumerateActiveMonitors()
    {
        var result = new List<MonitorDescriptor>();
        uint adapterIdx = 0;

        while (true)
        {
            var adapter = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
            if (!EnumDisplayDevicesW(null, adapterIdx++, ref adapter, 0))
                break;

            if ((adapter.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0)
                continue;

            string friendly = adapter.DeviceString;
            var mon = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
            if (EnumDisplayDevicesW(adapter.DeviceName, 0, ref mon, 0) && !string.IsNullOrWhiteSpace(mon.DeviceString))
                friendly = mon.DeviceString;

            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!EnumDisplaySettingsW(adapter.DeviceName, ENUM_CURRENT_SETTINGS, ref dm))
                continue;

            bool isPrimary = (adapter.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;
            var (isVirtual, providerName) = ClassifyVirtualAdapter(adapter.DeviceString, adapter.DeviceID);
            double dpiScale = QueryDpiScaleForPoint(dm.dmPositionX + 1, dm.dmPositionY + 1);

            result.Add(new MonitorDescriptor(
                DeviceName: adapter.DeviceName,
                FriendlyName: friendly,
                AdapterDescription: adapter.DeviceString,
                AdapterId: adapter.DeviceID,
                Left: dm.dmPositionX,
                Top: dm.dmPositionY,
                Width: (int)dm.dmPelsWidth,
                Height: (int)dm.dmPelsHeight,
                RefreshRateHz: (int)dm.dmDisplayFrequency,
                DpiScale: dpiScale,
                IsPrimary: isPrimary,
                IsActive: true,
                IsVirtualAdapter: isVirtual,
                VirtualProviderName: providerName));
        }

        return result;
    }

    public static (bool IsVirtual, string? ProviderName) ClassifyVirtualAdapter(string? description, string? deviceId)
    {
        string haystack = $"{description} {deviceId}";
        foreach (var (pattern, name) in KnownVirtualAdapters)
        {
            if (haystack.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return (true, name);
        }

        if (!string.IsNullOrWhiteSpace(deviceId) && deviceId.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase))
            return (true, "Root-Enumerated Virtual Display");

        return (false, null);
    }

    private static double QueryDpiScaleForPoint(int x, int y)
    {
        try
        {
            IntPtr hMon = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out uint dpiX, out _) == 0 && dpiX >= 72)
                return Math.Round(dpiX / 96.0, 2);
        }
        catch { }
        return 1.0;
    }

    public static IReadOnlyList<(string Name, string? DriverVersion, string? DeviceId)> QueryDisplayAdaptersWmi()
    {
        var list = new List<(string, string?, string?)>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion, PNPDeviceID FROM Win32_VideoController");
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    list.Add((
                        obj["Name"]?.ToString() ?? string.Empty,
                        obj["DriverVersion"]?.ToString(),
                        obj["PNPDeviceID"]?.ToString()));
                }
            }
        }
        catch { }
        return list;
    }

    #region Win32 Interop
    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x00000001;
    private const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;
    private const uint DM_POSITION = 0x00000020;
    private const uint DM_PELSWIDTH = 0x00080000;
    private const uint DM_PELSHEIGHT = 0x00100000;
    private const uint DM_DISPLAYFREQUENCY = 0x00400000;
    private const uint CDS_UPDATEREGISTRY = 0x00000001;
    private const uint CDS_GLOBAL = 0x00000008;
    private const uint CDS_NORESET = 0x10000000;
    private const int DISP_CHANGE_SUCCESSFUL = 0;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string lpszDeviceName, ref DEVMODEW lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExApply(string? lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private const int QDC_ONLY_ACTIVE_PATHS = 2;

    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_PATH_SOURCE_INFO { public LUID adapterId; public uint id, modeInfoIdx, statusFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_PATH_TARGET_INFO { public LUID adapterId; public uint id, modeInfoIdx, outputTechnology, rotation, scaling, refreshNum, refreshDen, scanLineOrdering; public int targetAvailable; public uint statusFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_PATH_INFO { public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo; public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo; public uint flags; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_MODE_INFO { public uint infoType, id; public LUID adapterId; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)] public byte[] union; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME { public int type; public uint size; public LUID adapterId; public uint id; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_SOURCE_DPI_SCALE_GET { public int type; public uint size; public LUID adapterId; public uint id; public int minScaleRel, curScaleRel, maxScaleRel; }
    [StructLayout(LayoutKind.Sequential)] private struct DISPLAYCONFIG_SOURCE_DPI_SCALE_SET { public int type; public uint size; public LUID adapterId; public uint id; public int scaleRel; }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(int flags, out uint numPath, out uint numMode);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(int flags, ref uint numPath, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint numMode, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topologyId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME req);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DPI_SCALE_GET req);
    [DllImport("user32.dll")] private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DPI_SCALE_SET req);
    #endregion
}
