using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace BCUKCompanion.ExpiredMinotaur.Wiz;

/// <summary>
/// Works out where discovery sends its request. A limited broadcast (255.255.255.255) leaves on one
/// adapter, picked by the routing table, so with a VPN or virtual switch it can miss the lights' network;
/// a subnet-directed broadcast per adapter reaches each network.
/// </summary>
public static class WizDiscoveryTargets
{
    /// <summary>One IPv4 address of an adapter, with its subnet mask.</summary>
    /// <param name="Address">The adapter's IPv4 address.</param>
    /// <param name="Mask">The subnet mask of that address.</param>
    internal readonly record struct AdapterAddress(IPAddress Address, IPAddress Mask);

    /// <summary>Lists the addresses to send discovery to for this PC: the limited broadcast plus each up adapter's subnet broadcast.</summary>
    /// <returns>The distinct target addresses, limited broadcast first.</returns>
    public static IReadOnlyList<IPAddress> ForThisMachine() => Build(EnumerateAdapterAddresses());

    /// <summary>Builds the target list from adapter addresses.</summary>
    /// <param name="adapterAddresses">The IPv4 addresses of the adapters that are up, loopback excluded.</param>
    /// <returns>The distinct targets: <see cref="IPAddress.Broadcast"/> first, then each subnet's directed broadcast.</returns>
    internal static IReadOnlyList<IPAddress> Build(IEnumerable<AdapterAddress> adapterAddresses)
    {
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        foreach (var adapter in adapterAddresses)
        {
            var broadcast = BroadcastAddress(adapter.Address, adapter.Mask);
            if (!targets.Contains(broadcast))
            {
                targets.Add(broadcast);
            }
        }

        return targets;
    }

    /// <summary>Computes a subnet's directed broadcast address.</summary>
    /// <param name="address">An IPv4 address in the subnet.</param>
    /// <param name="mask">The subnet mask.</param>
    /// <returns>The address with every host bit set, e.g. 192.168.1.255 for 192.168.1.20 / 255.255.255.0.</returns>
    internal static IPAddress BroadcastAddress(IPAddress address, IPAddress mask)
    {
        var addressBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        var result = new byte[4];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = (byte)(addressBytes[i] | ~maskBytes[i]);
        }

        return new IPAddress(result);
    }

    /// <summary>Reads the IPv4 addresses of every adapter that is up, skipping loopback.</summary>
    /// <returns>Each such address with its mask; empty if the adapters can't be read.</returns>
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Reads the real network adapters.")]
    private static List<AdapterAddress> EnumerateAdapterAddresses()
    {
        var found = new List<AdapterAddress>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                found.AddRange(adapter.GetIPProperties().UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.IPv4Mask is not null)
                    .Select(u => new AdapterAddress(u.Address, u.IPv4Mask)));
            }
        }
        catch (NetworkInformationException)
        {
            // Fall back to the limited broadcast alone.
        }

        return found;
    }
}
