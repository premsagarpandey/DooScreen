using System.Diagnostics;
using System.Text.RegularExpressions;
using DooScreen.Core.Models;
using DooScreen.Core.Services;

namespace DooScreen.Usb;

public sealed partial class AdbManager
{
    private readonly OfflineLogger _logger;
    private readonly string? _customAdbPath;

    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){3}(:\d+)?$", RegexOptions.Compiled)]
    private static partial Regex Ipv4SerialRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{4,64}$", RegexOptions.Compiled)]
    private static partial Regex SafeUsbSerialRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._]{2,128}$", RegexOptions.Compiled)]
    private static partial Regex SafePackageNameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._]{2,128}/[A-Za-z0-9._$]{1,128}$", RegexOptions.Compiled)]
    private static partial Regex SafeComponentNameRegex();

    public AdbManager(OfflineLogger logger, string? customAdbPath = null)
    {
        _logger = logger;
        _customAdbPath = customAdbPath;
    }

    public static bool IsSafeCustomAdbPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl)) return false;
        // Reject UNC/device paths to prevent remote SMB execution or NTLM credential leaks.
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return false;
        try
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            return string.Equals(Path.GetFileName(full), "adb.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public string? ResolveAdbPath()
    {
        var candidates = new List<string>();
        if (IsSafeCustomAdbPath(_customAdbPath))
            candidates.Add(Path.GetFullPath(_customAdbPath!));
        else if (!string.IsNullOrWhiteSpace(_customAdbPath))
            _logger.Warning("Security", "Ignored unsafe custom ADB path (must be a local adb.exe).");

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "platform-tools", "adb.exe"));
        candidates.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk", "platform-tools", "adb.exe"));

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir.Trim(), "adb.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Strictly rejects Wireless ADB / TCP / mDNS targets so DooScreen remains physical-USB-only.
    /// </summary>
    public static bool IsPhysicalUsbSerial(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return false;
        if (!SafeUsbSerialRegex().IsMatch(serial)) return false;
        if (serial.StartsWith('-')) return false;
        if (serial.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase)) return false;
        if (serial.Contains("_adb._tcp", StringComparison.OrdinalIgnoreCase)) return false;
        if (serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase)) return false;
        if (Ipv4SerialRegex().IsMatch(serial)) return false;
        return true;
    }

    public static bool IsValidPackageName(string packageName) =>
        !string.IsNullOrWhiteSpace(packageName) &&
        !packageName.StartsWith('-') &&
        SafePackageNameRegex().IsMatch(packageName);

    public static bool IsValidComponentName(string componentName) =>
        !string.IsNullOrWhiteSpace(componentName) &&
        !componentName.StartsWith('-') &&
        SafeComponentNameRegex().IsMatch(componentName);

    public static string MaskSerial(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return "unknown";
        if (serial.Length <= 4) return new string('*', serial.Length);
        if (serial.Length <= 8) return $"{serial[..2]}****";
        return $"{serial[..4]}****{serial[^2..]}";
    }

    public static IReadOnlyList<UsbDeviceInfo> ParseDevicesOutput(string stdout)
    {
        var list = new List<UsbDeviceInfo>();
        var lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) || line.StartsWith('*'))
                continue;

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            string serial = parts[0];
            string state = parts[1];
            bool isUsb = IsPhysicalUsbSerial(serial);
            if (!isUsb)
                continue; // Intentionally drop wireless/TCP/emulator ADB targets.

            string? model = null, device = null, product = null, transportId = null;
            for (int i = 2; i < parts.Length; i++)
            {
                var token = parts[i];
                int idx = token.IndexOf(':');
                if (idx <= 0 || idx == token.Length - 1) continue;
                var key = token[..idx];
                var val = token[(idx + 1)..];
                switch (key)
                {
                    case "model": model = val; break;
                    case "device": device = val; break;
                    case "product": product = val; break;
                    case "transport_id": transportId = val; break;
                }
            }

            list.Add(new UsbDeviceInfo(
                Serial: serial,
                MaskedSerial: MaskSerial(serial),
                State: state,
                Model: model,
                DeviceName: device,
                Product: product,
                TransportId: transportId,
                IsUsbPhysical: true,
                IsAuthorized: string.Equals(state, "device", StringComparison.OrdinalIgnoreCase)));
        }
        return list;
    }

    public async Task<IReadOnlyList<UsbDeviceInfo>> ListUsbDevicesAsync(CancellationToken ct = default)
    {
        var (ok, stdout, stderr) = await RunAdbAsync(new[] { "devices", "-l" }, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        if (!ok)
        {
            if (!string.IsNullOrWhiteSpace(stderr))
                _logger.Debug("ADB", $"adb devices failed: {stderr.Trim()}");
            return Array.Empty<UsbDeviceInfo>();
        }
        return ParseDevicesOutput(stdout);
    }

    public async Task<bool> ConfigureReverseTunnelAsync(string serial, int loopbackPort, CancellationToken ct = default)
    {
        if (!IsPhysicalUsbSerial(serial))
        {
            _logger.Warning("ADB", $"Refused reverse tunnel for non-USB serial {MaskSerial(serial)}.");
            return false;
        }
        if (loopbackPort < 1024 || loopbackPort > 65535)
            return false;

        var args = new[] { "-s", serial, "reverse", $"tcp:{loopbackPort}", $"tcp:{loopbackPort}" };
        var (ok, _, stderr) = await RunAdbAsync(args, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        if (ok)
            _logger.Info("ADB", $"Established USB reverse tunnel tcp:{loopbackPort} -> 127.0.0.1:{loopbackPort} for {MaskSerial(serial)}.");
        else
            _logger.Warning("ADB", $"Failed USB reverse tunnel for {MaskSerial(serial)}: {stderr.Trim()}");
        return ok;
    }

    public async Task RemoveReverseTunnelAsync(string serial, int loopbackPort, CancellationToken ct = default)
    {
        if (!IsPhysicalUsbSerial(serial) || loopbackPort < 1024 || loopbackPort > 65535) return;
        await RunAdbAsync(new[] { "-s", serial, "reverse", "--remove", $"tcp:{loopbackPort}" }, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
    }

    public async Task<bool> TryLaunchAndroidAppAsync(string serial, string componentName, CancellationToken ct = default)
    {
        if (!IsPhysicalUsbSerial(serial) || !IsValidComponentName(componentName)) return false;
        // Standard Android launch intent via authorized ADB — never bypasses lockscreen/OS security.
        var (ok, stdout, stderr) = await RunAdbAsync(
            new[] { "-s", serial, "shell", "am", "start", "-n", componentName },
            TimeSpan.FromSeconds(5),
            ct).ConfigureAwait(false);
        bool launched = ok && !stdout.Contains("Error", StringComparison.OrdinalIgnoreCase);
        if (!launched)
            _logger.Debug("ADB", $"Auto-launch skipped/restricted on {MaskSerial(serial)}: {stdout.Trim()} {stderr.Trim()}");
        return launched;
    }

    public async Task<bool> IsPackageInstalledAsync(string serial, string packageName, CancellationToken ct = default)
    {
        if (!IsPhysicalUsbSerial(serial) || !IsValidPackageName(packageName)) return false;
        var (ok, stdout, _) = await RunAdbAsync(
            new[] { "-s", serial, "shell", "pm", "path", packageName },
            TimeSpan.FromSeconds(5),
            ct).ConfigureAwait(false);
        return ok && stdout.Contains("package:", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<(bool Ok, string Message)> InstallApkAsync(string serial, string apkPath, CancellationToken ct = default)
    {
        if (!IsPhysicalUsbSerial(serial))
            return (false, "Only physical USB devices are supported.");
        if (string.IsNullOrWhiteSpace(apkPath) || apkPath.Any(char.IsControl))
            return (false, "Invalid APK path.");
        string fullApkPath = Path.GetFullPath(apkPath);
        if (!fullApkPath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || !File.Exists(fullApkPath))
            return (false, "Phone app APK was not found locally.");

        _logger.Info("ADB", $"Installing DooScreen Android app onto {MaskSerial(serial)} via USB...");
        var (ok, stdout, stderr) = await RunAdbAsync(
            new[] { "-s", serial, "install", "-r", fullApkPath },
            TimeSpan.FromSeconds(60),
            ct).ConfigureAwait(false);
        bool installed = ok && stdout.Contains("Success", StringComparison.OrdinalIgnoreCase);
        if (installed)
        {
            _logger.Info("ADB", $"Installed DooScreen Android app on {MaskSerial(serial)}.");
            return (true, "DooScreen app installed on your phone.");
        }

        string detail = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
        _logger.Warning("ADB", $"APK install failed on {MaskSerial(serial)}: {detail}");
        return (false, string.IsNullOrWhiteSpace(detail) ? "Could not install app. Unlock phone and try again." : detail);
    }

    private async Task<(bool Ok, string Stdout, string Stderr)> RunAdbAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        string? adbPath = ResolveAdbPath();
        if (string.IsNullOrWhiteSpace(adbPath))
            return (false, string.Empty, "adb.exe not found locally.");

        var psi = new ProcessStartInfo
        {
            FileName = adbPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };

        try
        {
            if (!process.Start())
                return (false, string.Empty, "Failed to start adb process.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            return (process.ExitCode == 0, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            return (false, string.Empty, "adb command timed out.");
        }
        catch (Exception ex)
        {
            return (false, string.Empty, ex.Message);
        }
    }
}
