using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Domain.Checks;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Checks;

public static class ChecksServices
{
    /// <summary>Everything that is needed to run checks (Worker only). Needs AddPingraSecrets.</summary>
    public static IServiceCollection AddPingraChecks(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPingraCheckOptions(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();
        services.TryAddSingleton<IEndpointConnector, TcpEndpointConnector>();
        services.TryAddSingleton<IJitterSource, RandomJitterSource>();
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<CheckOptions>>().Value;
            return new OutboundTargetPolicy(options.AllowedPrivateHosts, options.BlockedPorts ?? CheckOptions.DefaultBlockedPorts);
        });
        services.AddSingleton<GuardedConnector>();
        services.AddSingleton<ICheckExecutor, HttpCheckExecutor>();

        // In the order in which they are reported.
        services.AddSingleton<ICheckRule, ExpectedStatusRule>();
        services.AddSingleton<ICheckRule, MaxResponseTimeRule>();
        services.AddSingleton<ICheckRule, BodyContainsRule>();
        services.AddSingleton<CheckEvaluator>();
        services.AddScoped<RunCheck>();
        return services;
    }

    /// <summary>Claiming and completing (Worker only). Needs AddPingraPersistence and AddPingraChecks.</summary>
    public static IServiceCollection AddPingraCheckStores(this IServiceCollection services)
    {
        services.AddScoped<IMonitorLeases, LeaseStore>();
        services.AddScoped<ICheckStore, CheckStore>();
        services.TryAddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<CompleteCheck>();
        services.AddScoped<ISchemaCheck, SchemaCheck>();
        return services;
    }
}

internal sealed class RandomJitterSource : IJitterSource
{
    public double Next() => (Random.Shared.NextDouble() * 2) - 1;
}
