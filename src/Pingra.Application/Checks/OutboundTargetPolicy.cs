using System.Net;
using Pingra.Domain.Checks;

namespace Pingra.Application.Checks;

/// <summary>
/// Which addresses a check may connect to. Everything that is not public is refused, except for hosts that the
/// configuration names (the demo target), which may be loopback, private or unique-local.
/// </summary>
public sealed class OutboundTargetPolicy(IEnumerable<string> allowedPrivateHosts)
{
    private readonly HashSet<string> _allowedPrivateHosts = new(allowedPrivateHosts, StringComparer.OrdinalIgnoreCase);

    /// <summary>Refused before DNS is asked.</summary>
    public static bool IsRefusedName(string host) => AddressClassifier.EndsInNumber(host);

    public bool Allows(string host, IPAddress address) =>
        AddressClassifier.FindBlockReason(address) is null
        || (_allowedPrivateHosts.Contains(host) && AddressClassifier.IsLocal(address));
}
