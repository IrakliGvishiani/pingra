using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Security;
using Pingra.Infrastructure.Health;
using Pingra.Infrastructure.Persistence;
using Pingra.Infrastructure.Persistence.RowSecurity;
using Pingra.Infrastructure.Redis;
using Pingra.Infrastructure.Security;
using StackExchange.Redis;

namespace Pingra.Infrastructure;

public static class DependencyInjection
{
    public const string ReadyTag = "ready";

    public static IServiceCollection AddPingraPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<ICurrentTenant, CurrentTenant>();
        services.TryAddScoped<ICurrentUser, AnonymousUser>();
        services.TryAddScoped<IPresentedInvitation, PresentedInvitation>();

        services.TryAddScoped<SystemAccess>();
        services.TryAddScoped<RowSecuritySession>();
        services.TryAddScoped<Health.WorkerHeartbeats>();
        services.TryAddScoped<OperationalReadings>();
        services.AddDbContext<PingraDbContext>((sp, options) => options
            .UsePingraPostgres(sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString)
            .AddInterceptors(sp.GetRequiredService<RowSecuritySession>()));

        return services;
    }

    public static IServiceCollection AddPingraRedis(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RedisOptions>()
            .Bind(configuration.GetSection(RedisOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IConnectionMultiplexer>(sp =>
        {
            var config = ConfigurationOptions.Parse(sp.GetRequiredService<IOptions<RedisOptions>>().Value.ConnectionString);
            config.AbortOnConnectFail = false; // keep retrying in the background instead of crashing the host
            return ConnectionMultiplexer.Connect(config);
        });

        return services;
    }

    public static IServiceCollection AddPingraJwtOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services;
    }

    /// <summary>Encryption of stored secrets, for every host that writes or reads them.</summary>
    public static IServiceCollection AddPingraSecrets(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SecretEncryptionOptions>()
            .Bind(configuration.GetSection(SecretEncryptionOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();
        return services;
    }

    /// <summary>Readiness checks for the infrastructure the hosts depend on, tagged "ready".</summary>
    public static IHealthChecksBuilder AddPingraReadinessChecks(this IHealthChecksBuilder builder)
    {
        var timeout = TimeSpan.FromSeconds(3);
        builder.AddCheck<PostgresHealthCheck>("postgres", HealthStatus.Unhealthy, [ReadyTag], timeout);
        builder.AddCheck<RedisHealthCheck>("redis", HealthStatus.Unhealthy, [ReadyTag], timeout);
        return builder;
    }

    /// <summary>For the API: is a worker alive? Degraded when not, because the API itself still works.</summary>
    public static IHealthChecksBuilder AddWorkerHeartbeatCheck(this IHealthChecksBuilder builder)
    {
        builder.Services.AddOptions<HealthOptions>().BindConfiguration(HealthOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        return builder.AddCheck<WorkerHeartbeatHealthCheck>("worker", HealthStatus.Degraded, [ReadyTag], TimeSpan.FromSeconds(3));
    }

    /// <summary>For the Worker: does its own heartbeat reach the database?</summary>
    public static IHealthChecksBuilder AddOwnHeartbeatCheck(this IHealthChecksBuilder builder)
    {
        builder.Services.AddOptions<HealthOptions>().BindConfiguration(HealthOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        return builder.AddCheck<OwnHeartbeatHealthCheck>("heartbeat", HealthStatus.Unhealthy, [ReadyTag]);
    }
}
