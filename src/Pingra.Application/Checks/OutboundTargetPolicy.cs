using System.Net;
using Pingra.Domain.Checks;

namespace Pingra.Application.Checks;

/// <summary>
/// Which addresses and ports a check may connect to. Everything that is not public is refused, except for hosts that the
/// configuration names (the demo target), which may be loopback, private or unique-local.
/// </summary>
public sealed class OutboundTargetPolicy(IEnumerable<string> allowedPrivateHosts, IEnumerable<int> blockedPorts)
{
    private readonly HashSet<string> _allowedPrivateHosts = new(allowedPrivateHosts, StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _blockedPorts = [.. blockedPorts];

    /// <summary>Refused before DNS is asked.</summary>
    public static bool IsRefusedName(string host) => AddressClassifier.EndsInNumber(host);

    public bool IsAllowedPrivateHost(string host) => _allowedPrivateHosts.Contains(host);

    public bool Allows(string host, IPAddress address) =>
        AddressClassifier.FindBlockReason(address) is null
        || (_allowedPrivateHosts.Contains(host) && AddressClassifier.IsLocal(address));

    /// <summary>Ports of well-known services that are not HTTP are refused, so that checks cannot talk to them or scan for them.</summary>
    public bool AllowsPort(string host, int port) => !_blockedPorts.Contains(port) || _allowedPrivateHosts.Contains(host);
}
