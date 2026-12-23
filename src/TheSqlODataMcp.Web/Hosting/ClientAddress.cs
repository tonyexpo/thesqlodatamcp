using System.Net;
using System.Net.Sockets;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// The key under which a caller is rate limited and audited. IPv4-mapped IPv6 addresses collapse to their IPv4 form, and
/// an IPv6 address collapses to its /64 prefix: one subscriber normally owns a whole /64, so per-address buckets would
/// give an attacker 2^64 fresh limits.
/// </summary>
public static class ClientAddress
{
    public static string Key(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        if (!address.TryWriteBytes(bytes, out _))
        {
            return "unknown";
        }

        bytes[8..].Clear();
        return new IPAddress(bytes).ToString() + "/64";
    }
}
