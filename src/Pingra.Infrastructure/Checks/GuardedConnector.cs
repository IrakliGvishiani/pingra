using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Pingra.Application.Checks;
using Pingra.Domain.Checks;

namespace Pingra.Infrastructure.Checks;

/// <summary>Opens a connection to exactly this address. A seam, so that tests see where the guard connects to.</summary>
public interface IEndpointConnector
{
    /// <exception cref="SocketException">The connection cannot be established.</exception>
    Task<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken ct);
}

internal sealed class TcpEndpointConnector : IEndpointConnector
{
    public async Task<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken ct)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

internal sealed class SystemDnsResolver : IDnsResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            return []; // unknown, unreachable server, or not a valid name
        }
    }
}

/// <summary>Why the guard did not connect. Passes through the HTTP handler to the executor.</summary>
internal sealed class ConnectRefusedException(CheckErrorType type, string message) : IOException(message)
{
    public CheckErrorType Type { get; } = type;
}

/// <summary>
/// The SSRF guard, at the only place where a connection can be opened. The name is resolved once, and the connection
/// goes to one of the addresses that were checked. Nothing resolves it again, so an answer that changes in between
/// (DNS rebinding) has no effect.
/// </summary>
internal sealed class GuardedConnector(
    IDnsResolver resolver, OutboundTargetPolicy policy, IEndpointConnector connector, IOptions<CheckOptions> options, TimeProvider time)
{
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        if (!policy.AllowsPort(host, context.DnsEndPoint.Port))
        {
            throw Blocked(); // before DNS is asked
        }

        var resolved = await ResolveAsync(host, ct);
        var addresses = resolved.Where(address => policy.Allows(host, address)).ToList();
        if (addresses.Count == 0)
        {
            throw resolved.Count == 0
                ? new ConnectRefusedException(CheckErrorType.Dns, "The host name cannot be resolved.")
                : Blocked();
        }

        foreach (var address in addresses)
        {
            // One address that does not answer must not use up the time of the others.
            using var limit = new CancellationTokenSource(options.Value.AddressConnectTimeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
            try
            {
                return await connector.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), linked.Token);
            }
            catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                // The next address may work.
            }
        }

        throw new ConnectRefusedException(CheckErrorType.Connect, "The connection cannot be established.");
    }

    private async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        if (OutboundTargetPolicy.IsRefusedName(host) && !IPAddress.TryParse(host, out _))
        {
            throw Blocked();
        }

        return IPAddress.TryParse(host, out var literal)
            ? [literal]
            : [.. (await resolver.ResolveAsync(host, ct)).Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a)];
    }

    private static ConnectRefusedException Blocked() => new(CheckErrorType.Blocked, "The target address is not allowed.");
}
