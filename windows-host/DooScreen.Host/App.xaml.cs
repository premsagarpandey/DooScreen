using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using DooScreen.Core.Models;
using DooScreen.Core.Services;
using DooScreen.DisplayDriver;
using DooScreen.Host.Services;
using DooScreen.Host.ViewModels;
using DooScreen.Input;
using DooScreen.Usb;

namespace DooScreen.Host;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private ServiceProvider? _services;
    private TrayIconService? _trayIcon;
    private MainWindow? _mainWindow;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Local\DooScreenHostSingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("DooScreen is already running. Check the taskbar or system tray.", "DooScreen", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var sc = new ServiceCollection();
        sc.AddSingleton<OfflineLogger>();
        sc.AddSingleton<SettingsStore>();
        sc.AddSingleton<StartupService>();
        sc.AddSingleton<TaskbarSettingsService>();
        sc.AddSingleton<WindowRescueService>();
        sc.AddSingleton<IVirtualDisplayProvider, MttVddProvider>();
        sc.AddSingleton<IDisplayTopologyService, WindowsCcdDisplayManager>();
        sc.AddSingleton<IUsbDeviceMonitor>(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>().Load();
            return new UsbDeviceMonitor(sp.GetRequiredService<OfflineLogger>(), settings.CustomAdbPath);
        });
        sc.AddSingleton<IInputInjector, Win32InputInjector>();
        sc.AddSingleton<HostOrchestrator>();
        sc.AddSingleton(sp => new MainViewModel(
            sp.GetRequiredService<HostOrchestrator>(),
            sp.GetRequiredService<OfflineLogger>(),
            sp.GetRequiredService<StartupService>(),
            sp.GetRequiredService<TaskbarSettingsService>(),
            sp.GetRequiredService<IUsbDeviceMonitor>(),
            ApplyTheme,
            ExitApplication));
        sc.AddSingleton<MainWindow>();

        _services = sc.BuildServiceProvider();

        var orchestrator = _services.GetRequiredService<HostOrchestrator>();
        ApplyTheme(orchestrator.Settings.Theme);
        orchestrator.Initialize();

        SyncTrayIcon(orchestrator);
        orchestrator.StateChanged += () => Dispatcher.BeginInvoke(() =>
        {
            SyncTrayIcon(orchestrator);
            _trayIcon?.UpdateStatus(orchestrator.ConnectionState.ToString());
        });

        _mainWindow = _services.GetRequiredService<MainWindow>();
        _mainWindow.ApplyWindowChromeTheme(IsEffectiveDark(orchestrator.Settings.Theme));
        _mainWindow.Closing += (_, args) =>
        {
            if (!_isExiting && orchestrator.Settings.MinimizeToTrayOnClose)
            {
                args.Cancel = true;
                _mainWindow.Hide();
            }
            else if (!_isExiting)
            {
                ExitApplication();
            }
        };

        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
            _mainWindow.Show();
    }

    private void SyncTrayIcon(HostOrchestrator orchestrator)
    {
        if (_isExiting) return;
        bool wantTray = orchestrator.Settings.MinimizeToTrayOnClose;
        if (wantTray && _trayIcon is null)
        {
            _trayIcon = new TrayIconService();
            _trayIcon.Initialize(orchestrator.ConnectionState.ToString());
            _trayIcon.OpenRequested += () => Dispatcher.Invoke(ShowMainWindow);
            _trayIcon.ConnectRequested += () => _ = orchestrator.ConnectAsync();
            _trayIcon.RescueWindowsRequested += () => Dispatcher.Invoke(() => orchestrator.RescueWindowsToLaptop(switchToInternal: false));
            _trayIcon.DisconnectRequested += () => _ = orchestrator.DisconnectAsync();
            _trayIcon.ExitRequested += () => Dispatcher.Invoke(ExitApplication);
        }
        else if (!wantTray && _trayIcon is not null)
        {
            _trayIcon.Dispose();
            _trayIcon = null;
        }
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null) return;
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private void ExitApplication()
    {
        if (_isExiting) return;
        _isExiting = true;
        _trayIcon?.Dispose();
        _services?.GetService<MainViewModel>()?.Dispose();
        _services?.GetService<HostOrchestrator>()?.Dispose();
        _services?.GetService<OfflineLogger>()?.Dispose();
        _services?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    public void ApplyTheme(AppThemeMode mode)
    {
        bool useDark = mode switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            _ => IsWindowsDarkThemeEnabled()
        };

        string targetUri = useDark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml";
        var dicts = Resources.MergedDictionaries;
        if (dicts.Count > 0)
            dicts[0] = new ResourceDictionary { Source = new Uri(targetUri, UriKind.Relative) };

        if (_mainWindow is not null)
            _mainWindow.ApplyWindowChromeTheme(useDark);
    }

    private static bool IsEffectiveDark(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => IsWindowsDarkThemeEnabled()
    };

    private static bool IsWindowsDarkThemeEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value == 0;
        }
        catch { }
        return false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_isExiting) ExitApplication();
        base.OnExit(e);
    }
}
