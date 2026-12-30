using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using DooScreen.Core.Services;

namespace DooScreen.Usb;

/// <summary>
/// Persists paired Android peer keys protected by Windows DPAPI (CurrentUser scope).
/// Zero plaintext secrets touch disk, zero NuGet dependencies, and zero writes happen during streaming.
/// </summary>
public sealed class PairingStore
{
    private readonly OfflineLogger _logger;
    private readonly string _storePath;
    private readonly object _lock = new();
    private StoredState _state;

    public string HostId
    {
        get { lock (_lock) return _state.HostId; }
    }

    public string HostLabel => Environment.MachineName;

    public int PeerCount
    {
        get { lock (_lock) return _state.Peers.Count; }
    }

    private sealed class StoredPeer
    {
        public string Label { get; set; } = string.Empty;
        public string ProtectedKeyB64 { get; set; } = string.Empty;
        public DateTimeOffset PairedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    private sealed class StoredState
    {
        public string HostId { get; set; } = string.Empty;
        public Dictionary<string, StoredPeer> Peers { get; set; } = new(StringComparer.Ordinal);
    }

    public PairingStore(OfflineLogger logger, string? storePath = null)
    {
        _logger = logger;
        _storePath = storePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DooScreen", "paired_devices.json");
        _state = LoadOrInit();
    }

    public byte[]? GetPeerKey(string? peerId)
    {
        if (string.IsNullOrWhiteSpace(peerId)) return null;
        lock (_lock)
        {
            if (!_state.Peers.TryGetValue(peerId, out var peer) || string.IsNullOrWhiteSpace(peer.ProtectedKeyB64))
                return null;
            try
            {
                byte[] encrypted = Convert.FromBase64String(peer.ProtectedKeyB64);
                byte[]? key = DpapiUnprotect(encrypted);
                return key is { Length: 32 } ? key : null;
            }
            catch (Exception ex)
            {
                _logger.Warning("Security", $"Failed to unprotect saved pairing key: {ex.Message}");
                return null;
            }
        }
    }

    public void SavePeerKey(string peerId, string label, byte[] key32)
    {
        if (string.IsNullOrWhiteSpace(peerId) || key32.Length != 32)
            throw new ArgumentException("Invalid peer ID or pairing key length.");

        byte[] protectedBytes = DpapiProtect(key32);
        lock (_lock)
        {
            _state.Peers[peerId] = new StoredPeer
            {
                Label = label.Length > 64 ? label[..64] : label,
                ProtectedKeyB64 = Convert.ToBase64String(protectedBytes),
                PairedAtUtc = DateTimeOffset.UtcNow
            };
            SaveLocked();
        }
        _logger.Info("Security", $"Saved DPAPI-protected pairing key for device ({label}).");
    }

    public void ClearAllPeers()
    {
        lock (_lock)
        {
            _state.Peers.Clear();
            SaveLocked();
        }
        _logger.Info("Security", "Cleared all paired Android devices.");
    }

    private StoredState LoadOrInit()
    {
        try
        {
            if (File.Exists(_storePath))
            {
                string json = File.ReadAllText(_storePath);
                var parsed = JsonSerializer.Deserialize<StoredState>(json);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.HostId))
                {
                    parsed.Peers ??= new Dictionary<string, StoredPeer>(StringComparer.Ordinal);
                    return parsed;
                }
            }
        }
        catch
        {
            // Fall through to clean re-initialization.
        }

        var fresh = new StoredState
        {
            HostId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()
        };
        lock (_lock)
        {
            _state = fresh;
            SaveLocked();
        }
        return fresh;
    }

    private void SaveLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_storePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string tmp = _storePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _storePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.Warning("Security", $"Unable to save pairing store: {ex.Message}");
        }
    }

    #region Windows DPAPI (crypt32.dll — CurrentUser scope, zero external dependencies)
    private const uint CryptprotectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] DpapiProtect(byte[] plaintext)
    {
        var inBlob = new DATA_BLOB { cbData = plaintext.Length, pbData = Marshal.AllocHGlobal(plaintext.Length) };
        try
        {
            Marshal.Copy(plaintext, 0, inBlob.pbData, plaintext.Length);
            if (!CryptProtectData(ref inBlob, "DooScreenPairingKey", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptprotectUiForbidden, out var outBlob))
                throw new CryptographicException($"CryptProtectData failed (Win32 {Marshal.GetLastWin32Error()}).");
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally
            {
                LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inBlob.pbData);
        }
    }

    private static byte[]? DpapiUnprotect(byte[] ciphertext)
    {
        var inBlob = new DATA_BLOB { cbData = ciphertext.Length, pbData = Marshal.AllocHGlobal(ciphertext.Length) };
        try
        {
            Marshal.Copy(ciphertext, 0, inBlob.pbData, ciphertext.Length);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptprotectUiForbidden, out var outBlob))
                return null;
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally
            {
                LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inBlob.pbData);
        }
    }
    #endregion
}
