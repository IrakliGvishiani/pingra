using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Checks;
using Pingra.Infrastructure.Checks;
using Pingra.Integration.Tests.Checks;

namespace Pingra.Integration.Tests.Contracts;

/// <summary>What the guard relies on, for the real resolver and for the fake one. Asks no DNS server.</summary>
public abstract class DnsResolverContract
{
    protected abstract IDnsResolver Resolver { get; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected static T Real<T>()
        where T : notnull =>
        new ServiceCollection().AddPingraChecks(new ConfigurationBuilder().Build()).BuildServiceProvider().GetRequiredService<T>();

    [Fact]
    public async Task A_known_name_has_addresses()
    {
        var addresses = await Resolver.ResolveAsync("localhost", Ct);
        Assert.NotEmpty(addresses);
        Assert.All(addresses, a => Assert.True(IPAddress.IsLoopback(a)));
    }

    [Fact]
    public async Task A_name_that_cannot_exist_has_none_and_is_not_an_exception() =>
        Assert.Empty(await Resolver.ResolveAsync(new string('a', 300), Ct));
}

public sealed class FakeDnsResolverTests : DnsResolverContract
{
    protected override IDnsResolver Resolver { get; } = new FakeDnsResolver().Answer("localhost", "127.0.0.1");
}

public sealed class SystemDnsResolverTests : DnsResolverContract
{
    protected override IDnsResolver Resolver { get; } = Real<IDnsResolver>();
}

public abstract class EndpointConnectorContract
{
    protected abstract IEndpointConnector Connector { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Connects_to_exactly_the_endpoint()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await using var stream = await Connector.ConnectAsync((IPEndPoint)listener.LocalEndpoint, Ct);
        using var client = await listener.AcceptTcpClientAsync(Ct);
        await stream.WriteAsync("x"u8.ToArray(), Ct);
        var buffer = new byte[1];
        await client.GetStream().ReadExactlyAsync(buffer, Ct);
        Assert.Equal((byte)'x', buffer[0]);
    }

    [Fact]
    public async Task A_closed_port_is_a_socket_exception()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        listener.Stop();
        await Assert.ThrowsAsync<SocketException>(() => Connector.ConnectAsync(endpoint, Ct));
    }

    [Fact]
    public async Task Cancelling_is_a_cancellation() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Connector.ConnectAsync(new IPEndPoint(IPAddress.Loopback, 9), new CancellationToken(true)));
}

public sealed class RecordingConnectorTests : EndpointConnectorContract
{
    protected override IEndpointConnector Connector { get; } = new RecordingConnector();
}

public sealed class TcpEndpointConnectorTests : EndpointConnectorContract
{
    protected override IEndpointConnector Connector { get; } =
        new ServiceCollection().AddPingraChecks(new ConfigurationBuilder().Build()).BuildServiceProvider().GetRequiredService<IEndpointConnector>();
}

public sealed class JitterSourceTests
{
    [Fact]
    public void Is_spread_between_minus_one_and_one()
    {
        var source = new ServiceCollection().AddPingraChecks(new ConfigurationBuilder().Build())
            .BuildServiceProvider().GetRequiredService<IJitterSource>();
        var values = Enumerable.Range(0, 2000).Select(_ => source.Next()).ToList();
        Assert.All(values, v => Assert.InRange(v, -1, 1));
        Assert.True(values.Min() < -0.8 && values.Max() > 0.8, "not spread");
    }
}
