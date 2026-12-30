using DooScreen.Core.Models;
using DooScreen.Core.Services;

namespace DooScreen.DisplayDriver;

/// <summary>
/// Read/control adapter for an externally installed, user-approved VirtualDrivers/Virtual-Display-Driver (MIT).
/// Never bundles, downloads, or silently installs the driver or trusts root certificates.
/// Communicates with the live driver pipe (\\.\pipe\MTTVirtualDisplayPipe) when present.
/// </summary>
public sealed class MttVddProvider : IVirtualDisplayProvider
{
    public const string PipeName = "MTTVirtualDisplayPipe";
    public const string DefaultConfigPath = @"C:\VirtualDisplayDriver\vdd_settings.xml";
    private readonly OfflineLogger _logger;
    private readonly object _cacheLock = new();
    private VirtualAdapterStatus? _cachedStatus;
    private DateTimeOffset _cacheExpiresAt;

    public string ProviderName => "VirtualDrivers MttVDD Adapter";

    public MttVddProvider(OfflineLogger logger) => _logger = logger;

    public async Task<VirtualAdapterStatus> GetStatusAsync(CancellationToken ct = default)
    {
        lock (_cacheLock)
        {
            if (_cachedStatus is not null && DateTimeOffset.UtcNow < _cacheExpiresAt)
                return _cachedStatus;
        }

        var adapters = WindowsCcdDisplayManager.QueryDisplayAdaptersWmi();
        var match = adapters.FirstOrDefault(a =>
            WindowsCcdDisplayManager.ClassifyVirtualAdapter(a.Name, a.DeviceId).IsVirtual);

        bool pipeUp = await PingPipeAsync(ct).ConfigureAwait(false);

        if (string.IsNullOrEmpty(match.Name))
        {
            var missing = new VirtualAdapterStatus(
                DriverState: DriverState.NotInstalled,
                ProviderName: ProviderName,
                AdapterName: "None detected",
                DriverVersion: null,
                InfPath: null,
                SignatureStatus: "Not installed",
                IsMicrosoftSigned: false,
                ControlPipeAvailable: pipeUp,
                Details: "No Windows Indirect Display Driver (IddCx) adapter is currently installed. See docs/DRIVER_SETUP.md.");
            lock (_cacheLock) { _cachedStatus = missing; _cacheExpiresAt = DateTimeOffset.UtcNow.AddSeconds(10); }
            return missing;
        }

        string? catCandidate = FindDriverCatalog(match.Name);
        var sig = catCandidate is not null
            ? DriverSignatureInspector.InspectFile(catCandidate)
            : new SignatureInspectionResult(false, false, false, false, "", "", "Catalog path not located via DriverStore scan.");

        var state = pipeUp
            ? DriverState.Ready
            : sig.FileExists && !sig.ChainValid
                ? DriverState.InstalledUnsignedOrUntrusted
                : DriverState.Ready; // Adapter is loaded by Windows PnP (e.g. Parsec VDD / SudoVDA / VDD without pipe).

        var details = pipeUp
            ? $"Driver '{match.Name}' loaded and control pipe responsive."
            : $"Driver '{match.Name}' is loaded in Windows PnP; MttVDD control pipe not active (manage count via driver app or Windows Display Settings).";

        var status = new VirtualAdapterStatus(
            DriverState: state,
            ProviderName: ProviderName,
            AdapterName: match.Name,
            DriverVersion: match.DriverVersion,
            InfPath: catCandidate,
            SignatureStatus: sig.Summary,
            IsMicrosoftSigned: sig.IsMicrosoftHardwareSigned,
            ControlPipeAvailable: pipeUp,
            Details: details);
        lock (_cacheLock) { _cachedStatus = status; _cacheExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30); }
        return status;
    }

    private async Task<bool> PingPipeAsync(CancellationToken ct)
    {
        // IMPORTANT: Check pipe presence WITHOUT sending raw UTF-8 "PING" bytes.
        // MttVDD.dll v11.30.4.434's named-pipe parser crashes WUDFHost.exe (0xc0000409)
        // on unexpected UTF-8 probe payloads.
        await Task.CompletedTask;
        try
        {
            return Directory.EnumerateFiles(@"\\.\pipe\", PipeName).Any();
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> EnsureVirtualMonitorAsync(int width, int height, int refreshRateHz, CancellationToken ct = default)
    {
        // vdd_settings.xml already configures the virtual monitor count cleanly on driver load.
        // Avoid writing unverified binary/text payloads into MttVDD's live control pipe.
        await Task.CompletedTask;
        _logger.Info("Driver", "MttVDD driver is managed via vdd_settings.xml and Windows Display Settings (Extend).");
        return false;
    }

    public async Task ReleaseVirtualMonitorAsync(CancellationToken ct = default)
    {
        await Task.CompletedTask;
    }

    private static string? FindDriverCatalog(string adapterName)
    {
        try
        {
            string repo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DriverStore", "FileRepository");
            if (!Directory.Exists(repo)) return null;

            string token = adapterName.Contains("Parsec", StringComparison.OrdinalIgnoreCase) ? "mm.cat"
                : adapterName.Contains("Sudo", StringComparison.OrdinalIgnoreCase) ? "sudovda"
                : "mttvdd";

            foreach (var dir in Directory.EnumerateDirectories(repo))
            {
                if (!Path.GetFileName(dir).Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
                var cat = Directory.EnumerateFiles(dir, "*.cat").FirstOrDefault();
                if (cat is not null) return cat;
            }
        }
        catch { }
        return null;
    }
}
