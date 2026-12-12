using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pingra.Application.Checks;
using Pingra.Infrastructure.Checks;
using Pingra.Integration.Tests.Checks;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Logging;
using Serilog.Core;

namespace Pingra.Integration.Tests.Requests;

/// <summary>
/// An API host for the request runner: the real runner and guard, a fake DNS and a connector that only reaches loopback, the real
/// rate limit stores, and every log event kept. "localhost" and "other.test" may be local, "internal.test" (127.0.0.1) may not.
/// Every setting the tests rely on is set here, not taken from the defaults of a configuration file.
/// </summary>
public sealed class RunnerFixture : AccountsFixture
{
    public const int UserRunsPerMinute = 5;
    public const int MaxRequestBodyBytes = 1024;

    public FakeDnsResolver Dns { get; } = new FakeDnsResolver()
        .Answer("localhost", "127.0.0.1").Answer("other.test", "127.0.0.1").Answer("internal.test", "127.0.0.1");

    public RecordingConnector Connector { get; } = new();

    public CollectingSink Logs { get; } = new();

    protected override bool RealRateLimits => true;

    protected override Dictionary<string, string?> Settings => new()
    {
        ["Checks:AllowedPrivateHosts:0"] = "localhost",
        ["Checks:AllowedPrivateHosts:1"] = "other.test",
        ["Checks:AddressConnectTimeout"] = "00:00:05",
        ["RequestRunner:Timeout"] = "00:00:20",
        ["RequestRunner:ConnectTimeout"] = "00:00:10",
        ["RequestRunner:MaxRedirects"] = "5",
        ["RequestRunner:MaxRequestBodyBytes"] = MaxRequestBodyBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["RequestRunner:MaxResponseBytes"] = "65536",
        ["RequestRunner:MaxRequestHeaders"] = "30",
        ["RequestRunner:HistoryBodyBytes"] = "16384",
        ["RequestRunner:UserRunsPerMinute"] = UserRunsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["RequestRunner:UserRunsPerDay"] = "1000",
        ["RateLimiting:UserPerMinute"] = "10000",
    };

    protected override void ConfigureMore(IServiceCollection services)
    {
        services.RemoveAll<IDnsResolver>();
        services.AddSingleton<IDnsResolver>(Dns);
        services.RemoveAll<IEndpointConnector>();
        services.AddSingleton<IEndpointConnector>(Connector);
        services.AddSingleton<ILogEventSink>(Logs);
    }
}

[CollectionDefinition(Name)]
public sealed class RunnerCollection : ICollectionFixture<RunnerFixture>
{
    public const string Name = "Runner";
}
