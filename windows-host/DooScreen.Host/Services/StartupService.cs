using Microsoft.Win32;
using DooScreen.Core.Services;

namespace DooScreen.Host.Services;

/// <summary>
/// Manages standard per-user Windows startup entry (HKCU\...\Run) — requires no admin privileges.
/// </summary>
public sealed class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DooScreenHost";
    private readonly OfflineLogger _logger;

    public StartupService(OfflineLogger logger) => _logger = logger;

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (enabled)
            {
                string exe = Environment.ProcessPath ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    key.SetValue(ValueName, $"\"{exe}\" --minimized");
                    _logger.Info("Startup", "Enabled launch at Windows startup (HKCU Run).");
                }
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                _logger.Info("Startup", "Disabled launch at Windows startup.");
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("Startup", $"Unable to update startup entry: {ex.Message}");
        }
    }
}
