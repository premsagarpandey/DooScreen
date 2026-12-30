using System.Runtime.InteropServices;
using Microsoft.Win32;
using DooScreen.Core.Services;

namespace DooScreen.DisplayDriver;

/// <summary>
/// Controls standard per-user Windows 11 multi-monitor taskbar preferences
/// (HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced).
/// Requires no admin privileges and is 100% reversible anytime.
/// </summary>
public sealed class TaskbarSettingsService
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private readonly OfflineLogger _logger;

    public TaskbarSettingsService(OfflineLogger logger) => _logger = logger;

    public (bool ShowOnSecondary, bool SeparateTaskbars) ReadCurrent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
            int enabled = key?.GetValue("MMTaskbarEnabled") is int e ? e : 1;
            int mode = key?.GetValue("MMTaskbarMode") is int m ? m : 0;
            return (enabled != 0, mode == 2);
        }
        catch
        {
            return (true, false);
        }
    }

    public void Apply(bool showOnSecondary, bool separateTaskbars)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue("MMTaskbarEnabled", showOnSecondary ? 1 : 0, RegistryValueKind.DWord);
            key.SetValue("MMTaskbarMode", separateTaskbars ? 2 : 0, RegistryValueKind.DWord);
            BroadcastTrayChange();
            _logger.Info("Taskbar", $"Applied taskbar preferences: ShowOnPhone={showOnSecondary}, SeparateTaskbars={separateTaskbars}.");
        }
        catch (Exception ex)
        {
            _logger.Warning("Taskbar", $"Unable to update taskbar preferences: {ex.Message}");
        }
    }

    private static void BroadcastTrayChange()
    {
        try
        {
            SendMessageTimeoutW((IntPtr)0xFFFF, 0x001A, UIntPtr.Zero, "TraySettings", 2, 1000, out _);
        }
        catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);
}
