using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Zhiyu;

internal sealed record Adapter(string Id, string Name, string Address)
{
    // Only set at process startup for isolated smoke/preview runs. Keep the guest
    // listener separate from the trusted 127.0.0.1 listener, even when offline.
    internal const string GuestLoopback = "127.0.0.2";
    internal static bool TestLoopback { get; set; }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetBestInterface(uint destination, out uint index);

    public static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public static Adapter[] Discover()
    {
        if (TestLoopback) return [new("test-loopback", "本机访客测试", GuestLoopback)];
        // Consult the OS routing table without establishing any network connection.
        _ = GetBestInterface(0x01010101, out var best);
        List<(int Score, Adapter Entry)> addresses = [];
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
            if (nic.OperationalStatus != OperationalStatus.Up || !nic.Supports(NetworkInterfaceComponent.IPv4)
                || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            try {
                var ip = nic.GetIPProperties();
                var virtualNic = new[] { "Virtual", "WSL", "Docker", "Hyper-V", "VMware", "VPN", "TAP-", "TUN " }
                    .Any(s => (nic.Name + " " + nic.Description).Contains(s,StringComparison.OrdinalIgnoreCase));
                int score = (virtualNic ? 0 : 8) + (best == ip.GetIPv4Properties().Index ? 4 : 0)
                    + (ip.GatewayAddresses.Any(x => x.Address.AddressFamily == AddressFamily.InterNetwork) ? 2 : 0);
                foreach (var address in ip.UnicastAddresses.Where(a => IsPrivate(a.Address)))
                    addresses.Add((score, new(nic.Id, nic.Name, address.Address.ToString())));
            } catch (NetworkInformationException) { /* The adapter disappeared during enumeration. */ }
        }
        return addresses.OrderByDescending(x => x.Score).ThenBy(x => x.Entry.Address)
            .Select(x => x.Entry).DistinctBy(a => a.Address).ToArray();
    }
}
