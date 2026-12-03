using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pingra.Application.Alerts;
using Pingra.Application.Analytics;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Application.Incidents;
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

    /// <summary>Incidents and the outbox, for every host that changes monitors. Needs AddPingraPersistence.</summary>
    public static IServiceCollection AddPingraAlertStores(this IServiceCollection services)
    {
        services.AddScoped<IMonitorLock, LeaseStore>();
        services.AddScoped<IIncidents, IncidentStore>();
        services.AddScoped<IIncidentQueries, IncidentStore>();
        services.AddScoped<IAlertOutbox, AlertOutboxStore>();
        services.AddScoped<IAlertAudience, AlertOutboxStore>();
        services.AddScoped<IAlertChannels, AlertChannelStore>();
        services.AddScoped<IMonitorChannels, ChannelSelectionStore>();
        services.AddScoped<IChannelMonitors, ChannelSelectionStore>();
        services.AddScoped<ITestDeliveries, TestDeliveryStore>();
        services.AddScoped<IMemberDirectory, AlertChannelStore>();
        services.AddScoped<AlertEnqueuer>();
        services.AddScoped<IncidentTracker>();
        return services;
    }

    /// <summary>Rollups and retention (Worker only). Needs AddPingraPersistence.</summary>
    public static IServiceCollection AddPingraAnalytics(this IServiceCollection services)
    {
        services.AddScoped<ITenantDirectory, TenantDirectory>();
        services.AddScoped<IJobLeases, JobLeaseStore>();
        services.AddScoped<IRollupSource, RollupStore>();
        services.AddScoped<IRollups, RollupStore>();
        services.AddScoped<IRetentionStore, RetentionStore>();
        services.AddScoped<IAccountPurge, AccountPurgeStore>();
        services.TryAddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<RollUpPeriod>();
        services.AddScoped<BatchedPurge>();
        return services;
    }

    /// <summary>Claiming and completing (Worker only). Needs AddPingraPersistence, AddPingraChecks and AddPingraAlertStores.</summary>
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
