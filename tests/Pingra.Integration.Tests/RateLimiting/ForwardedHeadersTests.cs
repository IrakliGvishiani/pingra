using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.RateLimiting;

/// <summary>
/// The client address of the rate limits (and of sessions) behind a reverse proxy (ADR 0019). X-Forwarded-For is ignored unless
/// it is switched on, and then believed only from listed proxies, and only for as many hops as configured: a client cannot
/// choose its own address by sending the header itself.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ForwardedHeadersTests(ApiFixture fixture) : IAsyncDisposable
{
    private const string Proxy = "10.0.0.1";
    private const string Client = "198.51.100.7";

    private readonly ShiftedTimeProvider _time = new();
    private PingraApiFactory? _factory;
    private HttpClient? _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    private async Task StartAsync(Dictionary<string, string?>? proxy = null)
    {
        _time.Freeze();
        var settings = new Dictionary<string, string?> { ["RateLimiting:AuthPerMinute"] = "1" };
        foreach (var (key, value) in proxy ?? [])
        {
            settings[key] = value;
        }

        _factory = await fixture.CreateFactoryAsync(
            applyMigrations: true,
            realRateLimits: true,
            settings: settings,
            configureServices: services =>
            {
                services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, TestClientAddress>();
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(_time);
            });
        _client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    private static Dictionary<string, string?> Trusting(string? proxy = Proxy, string? network = null, int? hops = null)
    {
        var settings = new Dictionary<string, string?> { ["ReverseProxy:Enabled"] = "true" };
        if (proxy is not null)
        {
            settings["ReverseProxy:TrustedProxies:0"] = proxy;
        }

        if (network is not null)
        {
            settings["ReverseProxy:TrustedNetworks:0"] = network;
        }

        if (hops is not null)
        {
            settings["ReverseProxy:Hops"] = hops.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return settings;
    }

    /// <summary>A sign-in that fails: 401 while the bucket of the address has room, 429 after one request per minute.</summary>
    private async Task<HttpStatusCode> LoginAsync(string from, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = "nobody@example.com", password = "Change_Me-1234!" }),
        };
        request.Headers.Add(TestClientAddress.Header, from);
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        using var response = await _client!.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task By_default_the_header_is_ignored_and_the_connection_address_counts()
    {
        await StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(Client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(Client, "203.0.113.2"));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync("198.51.100.8"));
    }

    [Fact]
    public async Task Behind_a_trusted_proxy_each_forwarded_client_has_its_own_bucket()
    {
        await StartAsync(Trusting());

        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(Proxy, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(Proxy, "203.0.113.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(Proxy, "203.0.113.1"));
    }

    [Fact]
    public async Task A_client_that_sends_the_header_itself_is_not_believed()
    {
        await StartAsync(Trusting());

        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(Client, "203.0.113.3"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(Client, "203.0.113.4"));
    }

    [Fact]
    public async Task Addresses_that_the_client_wrote_into_the_header_before_the_proxy_are_not_believed()
    {
        await StartAsync(Trusting());

        // The proxy appends the address it saw; whatever the client sent comes before it.
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(Proxy, "203.0.113.20, 203.0.113.5"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(Proxy, "203.0.113.21, 203.0.113.5"));
    }

    [Fact]
    public async Task No_more_hops_are_followed_than_configured_even_when_the_client_is_in_a_trusted_network()
    {
        await StartAsync(Trusting(proxy: null, network: "10.0.0.0/8"));

        // An internal client 10.5.5.5 writes an address of its choice; the one proxy appends 10.5.5.5.
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(Proxy, "203.0.113.40, 10.5.5.5"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(Proxy, "203.0.113.41, 10.5.5.5"));
    }

    [Fact]
    public async Task Two_trusted_hops_are_followed_when_configured()
    {
        await StartAsync(Trusting(proxy: null, network: "10.0.0.0/8", hops: 2));

        // Client → edge proxy 10.1.1.1 → inner proxy 10.0.0.1 → API.
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(Proxy, "203.0.113.30, 10.1.1.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(Proxy, "203.0.113.31, 10.1.1.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(Proxy, "evil, 203.0.113.30, 10.1.1.1"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "0.0.0.0/0")]
    [InlineData(null, "::/0")]
    [InlineData("not-an-address", null)]
    [InlineData(null, "10.0.0.0/33")]
    public async Task Switching_it_on_without_a_precise_list_of_proxies_stops_the_start(string? proxy, string? network)
    {
        var factory = await fixture.CreateFactoryAsync(settings: Trusting(proxy, network));
        await using (factory)
        {
            var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
            Assert.Contains(Chain(error), e => e.Message.Contains("ReverseProxy", StringComparison.Ordinal));
        }
    }

    private static IEnumerable<Exception> Chain(Exception error) =>
        error is AggregateException aggregate
            ? [error, .. aggregate.InnerExceptions.SelectMany(Chain)]
            : error.InnerException is { } inner ? [error, .. Chain(inner)] : [error];
}
