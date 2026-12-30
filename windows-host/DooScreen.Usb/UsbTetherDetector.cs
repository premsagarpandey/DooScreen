using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DooScreen.Core.Services;

namespace DooScreen.Usb;

public sealed record UsbTetherLink(
    string AdapterName,
    string AdapterDescription,
    IPAddress LocalAddress,
    IPAddress PhoneGatewayAddress);

/// <summary>
/// Detects a physical USB Tethering (RNDIS / NCM / ECM) adapter between Windows and Android.
/// Allows 100% offline USB-cable streaming WITHOUT Developer Options or USB Debugging
/// (keeps UPI, Banking, and DigiLocker apps working normally on the phone).
/// Strictly excludes Wi-Fi, Bluetooth, PCIe Ethernet, VPN, and virtual adapters.
/// </summary>
public static class UsbTetherDetector
{
    private static readonly string[] IncludeKeywords =
    {
        "Remote NDIS",
        "RNDIS",
        "USB Ethernet",
        "USB NDIS",
        "Android",
        "Tether",
        "CDC NCM",
        "CDC ECM",
        "NCM",
        "iQOO",
        "vivo",
        "Nothing",
        "Samsung",
        "Xiaomi",
        "OnePlus",
        "Pixel"
    };

    private static readonly string[] ExcludeKeywords =
    {
        "Wi-Fi",
        "Wireless",
        "802.11",
        "Bluetooth",
        "PCIe",
        "Intel(R) Ethernet",
        "Killer",
        "VMware",
        "VirtualBox",
        "Hyper-V",
        "WSL",
        "Loopback",
        "VPN",
        "TAP-Windows",
        "WireGuard",
        "Tailscale"
    };

    public static UsbTetherLink? FindActiveUsbTetherLink(OfflineLogger? logger = null)
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback
                    or NetworkInterfaceType.Wireless80211
                    or NetworkInterfaceType.Tunnel
                    or NetworkInterfaceType.Ppp)
                    continue;

                string desc = ni.Description ?? string.Empty;
                string name = ni.Name ?? string.Empty;
                string combined = $"{name} {desc}";

                if (ExcludeKeywords.Any(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!IncludeKeywords.Any(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var props = ni.GetIPProperties();
                var localInfo = props.UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivateIpv4(u.Address));
                var gatewayIp = props.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && IsPrivateIpv4(a));

                if (localInfo is null || gatewayIp is null || localInfo.Address.Equals(gatewayIp))
                    continue;

                var localIp = localInfo.Address;
                var mask = localInfo.IPv4Mask ?? IPAddress.Parse("255.255.255.0");
                if (!IsSameSubnet(localIp, gatewayIp, mask))
                    continue;

                logger?.Debug("USB-Tether", $"Detected USB tethering adapter '{name}' ({desc}).");
                return new UsbTetherLink(name, desc, localIp, gatewayIp);
            }
        }
        catch (Exception ex)
        {
            logger?.Debug("USB-Tether", $"USB tether adapter scan note: {ex.Message}");
        }
        return null;
    }

    public static bool IsPrivateIpv4(IPAddress addr)
    {
        if (addr.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = addr.GetAddressBytes();
        return b[0] == 10
               || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
               || (b[0] == 192 && b[1] == 168);
    }

    public static bool IsSameSubnet(IPAddress a, IPAddress b, IPAddress mask)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork ||
            b.AddressFamily != AddressFamily.InterNetwork ||
            mask.AddressFamily != AddressFamily.InterNetwork)
            return false;

        byte[] ba = a.GetAddressBytes();
        byte[] bb = b.GetAddressBytes();
        byte[] bm = mask.GetAddressBytes();
        for (int i = 0; i < 4; i++)
        {
            if ((ba[i] & bm[i]) != (bb[i] & bm[i]))
                return false;
        }
        return true;
    }
}
