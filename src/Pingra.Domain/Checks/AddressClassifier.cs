using System.Net;
using System.Net.Sockets;

namespace Pingra.Domain.Checks;

/// <summary>Why an address is not a public one. For tests and documentation; it is never shown to users.</summary>
public enum BlockReason
{
    ThisNetwork,
    Loopback,
    Private,
    SharedAddressSpace,
    LinkLocal,
    ProtocolAssignments,
    Documentation,
    Benchmarking,
    Multicast,
    Reserved,
    Unspecified,
    UniqueLocal,
    Relay,
    Tunnel,
    NotGlobalUnicast,
}

/// <summary>
/// Decides whether an address belongs to the public internet. Pure: no DNS, no configuration. IPv6 addresses that carry
/// an IPv4 address are judged by that address.
/// </summary>
public static class AddressClassifier
{
    private static readonly (IPNetwork Network, BlockReason Reason)[] _v4 =
    [
        (IPNetwork.Parse("0.0.0.0/8"), BlockReason.ThisNetwork),
        (IPNetwork.Parse("10.0.0.0/8"), BlockReason.Private),
        (IPNetwork.Parse("100.64.0.0/10"), BlockReason.SharedAddressSpace),
        (IPNetwork.Parse("127.0.0.0/8"), BlockReason.Loopback),
        (IPNetwork.Parse("169.254.0.0/16"), BlockReason.LinkLocal), // cloud metadata services
        (IPNetwork.Parse("172.16.0.0/12"), BlockReason.Private),
        (IPNetwork.Parse("192.0.0.0/24"), BlockReason.ProtocolAssignments),
        (IPNetwork.Parse("192.0.2.0/24"), BlockReason.Documentation),
        (IPNetwork.Parse("192.88.99.0/24"), BlockReason.Relay),
        (IPNetwork.Parse("192.168.0.0/16"), BlockReason.Private),
        (IPNetwork.Parse("198.18.0.0/15"), BlockReason.Benchmarking),
        (IPNetwork.Parse("198.51.100.0/24"), BlockReason.Documentation),
        (IPNetwork.Parse("203.0.113.0/24"), BlockReason.Documentation),
        (IPNetwork.Parse("224.0.0.0/4"), BlockReason.Multicast),
        (IPNetwork.Parse("240.0.0.0/4"), BlockReason.Reserved), // with the broadcast address
    ];

    private static readonly (IPNetwork Network, BlockReason Reason)[] _v6 =
    [
        (IPNetwork.Parse("fe80::/10"), BlockReason.LinkLocal),
        (IPNetwork.Parse("fc00::/7"), BlockReason.UniqueLocal),
        (IPNetwork.Parse("ff00::/8"), BlockReason.Multicast),
        (IPNetwork.Parse("2001:db8::/32"), BlockReason.Documentation),
        (IPNetwork.Parse("3fff::/20"), BlockReason.Documentation),
        (IPNetwork.Parse("2001::/32"), BlockReason.Tunnel), // Teredo
        (IPNetwork.Parse("2002::/16"), BlockReason.Tunnel), // 6to4
        (IPNetwork.Parse("2001::/23"), BlockReason.ProtocolAssignments),
    ];

    // Instance services of AWS (metadata, time, DNS), although the range is unique-local.
    private static readonly IPNetwork _cloudServices = IPNetwork.Parse("fd00:ec2::/32");

    private static readonly IPNetwork _compatible = IPNetwork.Parse("::/96");
    private static readonly IPNetwork _nat64 = IPNetwork.Parse("64:ff9b::/96");
    private static readonly IPNetwork _globalUnicast = IPNetwork.Parse("2000::/3");

    /// <summary>Null for a public address.</summary>
    public static BlockReason? FindBlockReason(IPAddress address)
    {
        if (address.AddressFamily is AddressFamily.InterNetwork)
        {
            return Find(_v4, address);
        }

        // A zone must not decide anything.
        var bytes = address.GetAddressBytes();
        var plain = new IPAddress(bytes);
        if (plain.Equals(IPAddress.IPv6Any))
        {
            return BlockReason.Unspecified;
        }

        if (plain.Equals(IPAddress.IPv6Loopback))
        {
            return BlockReason.Loopback;
        }

        if (plain.IsIPv4MappedToIPv6 || _compatible.Contains(plain) || _nat64.Contains(plain))
        {
            return Find(_v4, new IPAddress(bytes.AsSpan(12)));
        }

        // Deny by default: only 2000::/3 is assigned to the public internet.
        return Find(_v6, plain) ?? (_globalUnicast.Contains(plain) ? null : BlockReason.NotGlobalUnicast);
    }

    /// <summary>Loopback, private or unique-local: what the configuration may open for a demo host. Never metadata services.</summary>
    public static bool IsLocal(IPAddress address) =>
        FindBlockReason(address) is BlockReason.Loopback or BlockReason.Private or BlockReason.UniqueLocal
        && !_cloudServices.Contains(address);

    /// <summary>
    /// A name whose last label is a number, for example "127.0.0.1." or "08.0.0.1". It is not an address for System.Uri,
    /// but some resolvers read it as one. No public name looks like this.
    /// </summary>
    public static bool EndsInNumber(string host)
    {
        var name = host.EndsWith('.') ? host[..^1] : host;
        var label = name[(name.LastIndexOf('.') + 1)..];
        return label.Length > 0
            && (label.All(char.IsAsciiDigit)
                || (label.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && label[2..].All(char.IsAsciiHexDigit)));
    }

    private static BlockReason? Find((IPNetwork Network, BlockReason Reason)[] rules, IPAddress address)
    {
        foreach (var (network, reason) in rules)
        {
            if (network.Contains(address))
            {
                return reason;
            }
        }

        return null;
    }
}
