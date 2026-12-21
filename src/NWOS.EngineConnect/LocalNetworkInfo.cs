using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NWOS.EngineConnect;

public sealed record LocalNetworkAddress(string Address, string InterfaceName, NetworkInterfaceType InterfaceType);

public sealed class LocalNetworkInfo
{
    public IReadOnlyList<LocalNetworkAddress> GetAddresses()
    {
        var result = new List<LocalNetworkAddress>();
        try
        {
            foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (networkInterface.OperationalStatus != OperationalStatus.Up
                    || networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback
                        or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var properties = networkInterface.GetIPProperties();
                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork
                        || IPAddress.IsLoopback(unicast.Address))
                    {
                        continue;
                    }

                    if (unicast.Address.GetAddressBytes() is [169, 254, _, _])
                    {
                        continue;
                    }

                    result.Add(new LocalNetworkAddress(
                        unicast.Address.ToString(),
                        networkInterface.Name,
                        networkInterface.NetworkInterfaceType));
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        return result
            .OrderByDescending(address => address.InterfaceType == NetworkInterfaceType.Wireless80211)
            .ThenByDescending(address => address.InterfaceType == NetworkInterfaceType.Ethernet)
            .ThenBy(address => address.InterfaceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public string? GetPrimaryIpAddress()
    {
        var addresses = GetAddresses();
        return addresses.FirstOrDefault()?.Address;
    }
}
