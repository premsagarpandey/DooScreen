using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using DooScreen.Host.Services;
using DooScreen.Host.ViewModels;

namespace DooScreen.Host;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;
    private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0;
    private static readonly Guid GuidConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    private readonly HostOrchestrator _orchestrator;
    private HwndSource? _hwndSource;
    private IntPtr _powerNotifyHandle;
    private bool _useDarkChrome = true;

    public MainWindow(MainViewModel viewModel, HostOrchestrator orchestrator)
    {
        InitializeComponent();
        DataContext = viewModel;
        _orchestrator = orchestrator;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDwmChrome();
        RegisterPowerNotifications();
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterPowerNotifications();
        base.OnClosed(e);
    }

    public void ApplyWindowChromeTheme(bool useDark)
    {
        _useDarkChrome = useDark;
        ApplyDwmChrome();
    }

    private void RegisterPowerNotifications()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);

            Guid g = GuidConsoleDisplayState;
            _powerNotifyHandle = RegisterPowerSettingNotification(hwnd, ref g, DEVICE_NOTIFY_WINDOW_HANDLE);
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        catch { }
    }

    private void UnregisterPowerNotifications()
    {
        try
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            if (_powerNotifyHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_powerNotifyHandle);
                _powerNotifyHandle = IntPtr.Zero;
            }
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;
        }
        catch { }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
            _orchestrator.OnHostDisplayPowerChanged(displayIsOn: false);
        else if (e.Mode == PowerModes.Resume)
            _orchestrator.OnHostDisplayPowerChanged(displayIsOn: true);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_POWERBROADCAST && wParam.ToInt32() == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
        {
            try
            {
                var ps = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(lParam);
                if (ps.PowerSetting == GuidConsoleDisplayState && ps.DataLength >= 4)
                {
                    int state = Marshal.ReadInt32(lParam, Marshal.OffsetOf<POWERBROADCAST_SETTING>(nameof(POWERBROADCAST_SETTING.Data)).ToInt32());
                    if (state == 0)
                        _orchestrator.OnHostDisplayPowerChanged(displayIsOn: false);
                    else if (state == 1)
                        _orchestrator.OnHostDisplayPowerChanged(displayIsOn: true);
                }
            }
            catch { }
        }
        return IntPtr.Zero;
    }

    private void ApplyDwmChrome()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = _useDarkChrome ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            // COLORREF is 0x00BBGGRR — true #000000 jet black caption in Dark mode, crisp #FAFAFA in Light mode.
            int caption = _useDarkChrome ? 0x00000000 : 0x00FAFAFA;
            int text = _useDarkChrome ? 0x00FFFFFF : 0x00111111;
            int border = _useDarkChrome ? 0x001F1F1F : 0x00E5E5E5;
            DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref text, sizeof(int));
            DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref border, sizeof(int));
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct POWERBROADCAST_SETTING
    {
        public Guid PowerSetting;
        public uint DataLength;
        public byte Data;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
}
