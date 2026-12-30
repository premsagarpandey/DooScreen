using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace DooScreen.Host.Services;

/// <summary>
/// Pure Win32 Shell_NotifyIconW system tray icon (avoids WinForms dependency/theming clashes).
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WM_APP_TRAY = 0x8001;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;
    private const uint LR_DEFAULTSIZE = 0x0040;

    private HwndSource? _hwndSource;
    private NOTIFYICONDATA _nid;
    private IntPtr _customIconHandle;
    private ContextMenu? _menu;
    private bool _added;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? ConnectRequested;
    public event Action? RescueWindowsRequested;
    public event Action? DisconnectRequested;
    public event Action? ExitRequested;

    public void Initialize(string initialStatus)
    {
        var parameters = new HwndSourceParameters("DooScreenTraySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        _menu = BuildMenu(initialStatus);

        IntPtr iconHandle = IntPtr.Zero;
        string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "DooScreen.ico");
        if (System.IO.File.Exists(iconPath))
        {
            _customIconHandle = LoadImageW(IntPtr.Zero, iconPath, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
            iconHandle = _customIconHandle;
        }
        if (iconHandle == IntPtr.Zero)
            iconHandle = LoadIcon(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION

        _nid = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwndSource.Handle,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_APP_TRAY,
            hIcon = iconHandle,
            szTip = TruncateTip($"DooScreen — {initialStatus}")
        };

        _added = Shell_NotifyIconW(NIM_ADD, ref _nid);
    }

    public void UpdateStatus(string status)
    {
        if (!_added || _disposed) return;
        _nid.szTip = TruncateTip($"DooScreen — {status}");
        Shell_NotifyIconW(NIM_MODIFY, ref _nid);
        if (_menu is not null && _menu.Items.Count > 1 && _menu.Items[1] is MenuItem statusItem)
            statusItem.Header = $"Status: {status}";
    }

    private ContextMenu BuildMenu(string status)
    {
        var menu = new ContextMenu();
        var openItem = new MenuItem { Header = "Open DooScreen", FontWeight = FontWeights.SemiBold };
        openItem.Click += (_, _) => OpenRequested?.Invoke();

        var statusItem = new MenuItem { Header = $"Status: {status}", IsEnabled = false };
        var connectItem = new MenuItem { Header = "Connect USB" };
        connectItem.Click += (_, _) => ConnectRequested?.Invoke();

        var rescueItem = new MenuItem { Header = "Bring All Windows to Laptop" };
        rescueItem.Click += (_, _) => RescueWindowsRequested?.Invoke();

        var disconnectItem = new MenuItem { Header = "Disconnect" };
        disconnectItem.Click += (_, _) => DisconnectRequested?.Invoke();

        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(openItem);
        menu.Items.Add(statusItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(connectItem);
        menu.Items.Add(rescueItem);
        menu.Items.Add(disconnectItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);
        return menu;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_APP_TRAY)
        {
            int eventCode = lParam.ToInt32();
            if (eventCode == WM_LBUTTONDBLCLK)
            {
                OpenRequested?.Invoke();
                handled = true;
            }
            else if (eventCode == WM_RBUTTONUP && _menu is not null)
            {
                SetForegroundWindow(hwnd);
                _menu.IsOpen = true;
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private static string TruncateTip(string text) => text.Length > 127 ? text[..127] : text;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added)
        {
            Shell_NotifyIconW(NIM_DELETE, ref _nid);
            _added = false;
        }
        if (_customIconHandle != IntPtr.Zero)
        {
            DestroyIcon(_customIconHandle);
            _customIconHandle = IntPtr.Zero;
        }
        _hwndSource?.Dispose();
        _hwndSource = null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
