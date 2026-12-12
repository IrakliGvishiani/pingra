using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pingra.Application.Checks;
using Pingra.Application.Requests;
using Pingra.Domain.Monitors;
using Pingra.Domain.Requests;
using Pingra.Infrastructure.Checks;
using Pingra.Infrastructure.Requests;
using Pingra.Integration.Tests.Checks;

namespace Pingra.Integration.Tests.Requests;

/// <summary>
/// The real request runner with a fake DNS, a connector that only really connects to loopback, and a clock that only the test moves.
/// "localhost" and "other.test" may be local (Checks:AllowedPrivateHosts), nothing else. Every setting the tests rely on is set here.
/// </summary>
public sealed class RunnerLab : IAsyncDisposable
{
    public const int ResponseLimit = 64 * 1024;

    private readonly ServiceProvider _services;
    private readonly List<TestServer> _servers = [];

    public RunnerLab(Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Checks:AllowedPrivateHosts:0"] = "localhost",
            ["Checks:AllowedPrivateHosts:1"] = "other.test",
            ["Checks:AddressConnectTimeout"] = "00:00:05",
            ["RequestRunner:Timeout"] = "00:00:20",
            ["RequestRunner:ConnectTimeout"] = "00:00:10",
            ["RequestRunner:MaxRedirects"] = "5",
            ["RequestRunner:MaxResponseBytes"] = ResponseLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RequestRunner:MaxResponseHeaders"] = "100",
        }).AddInMemoryCollection(settings ?? []).Build();
        Dns.Answer("localhost", "127.0.0.1").Answer("other.test", "127.0.0.1").Answer("internal.test", "127.0.0.1");
        _services = new ServiceCollection()
            .AddSingleton<TimeProvider>(Time)
            .AddSingleton<IDnsResolver>(Dns)
            .AddSingleton<IEndpointConnector>(Connector)
            .AddLogging()
            .AddPingraCheckOptions(configuration)
            .AddPingraRequestRunner(configuration)
            .BuildServiceProvider();
    }

    public FakeDnsResolver Dns { get; } = new();

    public RecordingConnector Connector { get; } = new();

    /// <summary>Starts at a fixed time and stands still: timeouts fire only when a test advances it.</summary>
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));

    public IRequestRunner Runner => _services.GetRequiredService<IRequestRunner>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<TestServer> ServeAsync(RequestDelegate handler)
    {
        var server = await TestServer.StartAsync(handler);
        _servers.Add(server);
        return server;
    }

    public static OutboundRequest Request(
        string url,
        RequestMethod method = RequestMethod.GET,
        RequestBodyType bodyType = RequestBodyType.None,
        string? body = null,
        params RequestHeader[] headers)
    {
        var errors = new List<Pingra.Domain.Common.FieldError>();
        return OutboundRequest.Create(
                method, MonitorUrl.Parse(url, "url", errors), headers, bodyType, body, new RequestLimits(2048, 30, 16 * 1024, 256 * 1024), errors)
            ?? throw new ArgumentException($"Invalid request: {string.Join(", ", errors.Select(e => e.Code))}", nameof(url));
    }

    public Task<RunResult> RunAsync(OutboundRequest request) => Runner.RunAsync(request, Ct);

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }
    }
}
