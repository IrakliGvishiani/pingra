using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Application.Requests;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Checks;
using Pingra.Infrastructure.Persistence;
using Pingra.Infrastructure.RateLimiting;

namespace Pingra.Infrastructure.Requests;

public static class RequestRunnerServices
{
    /// <summary>
    /// The request runner (API only, ADR 0023). Uses the outbound client and guard of the check engine with the same Checks options.
    /// Needs AddPingraPersistence, AddPingraCheckOptions and an <see cref="IRateLimitStore"/>.
    /// </summary>
    public static IServiceCollection AddPingraRequestRunner(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RequestRunnerOptions>()
            .Bind(configuration.GetSection(RequestRunnerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<RequestRunnerOptions>>().Value.ToLimits());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();
        services.TryAddSingleton<IEndpointConnector, TcpEndpointConnector>();
        services.TryAddSingleton<GuardedConnector>();
        services.AddSingleton<IRequestRunner, HttpRequestRunner>();
        services.AddSingleton<IRequestRunMetrics, RequestRunnerMetrics>();
        services.AddScoped<IRunLimiter, RunLimiter>();
        services.AddScoped<IRequestRuns, RequestRunStore>();
        services.AddScoped<ICurrentPlan, CurrentPlan>();
        return services;
    }
}

/// <summary>
/// Four buckets, taken together or not at all: per member a minute and a day (configuration, across organizations, so that many
/// organizations do not multiply what one person can send), per organization a minute and a day (its plan).
/// </summary>
internal sealed class RunLimiter(IRateLimitStore store, IOptions<RequestRunnerOptions> options, TimeProvider time) : IRunLimiter
{
    private static readonly TimeSpan _minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _day = TimeSpan.FromDays(1);

    public async Task<RunLimitDecision> TakeAsync(Guid userId, Guid organizationId, Plan plan, CancellationToken ct)
    {
        var settings = options.Value;
        var decision = await store.TakeAsync(
            [
                new RateLimitBucket($"runner:user:{userId}:minute", settings.UserRunsPerMinute, _minute),
                new RateLimitBucket($"runner:user:{userId}:day", settings.UserRunsPerDay, _day),
                new RateLimitBucket($"runner:org:{organizationId}:minute", plan.RequestRunsPerMinute, _minute),
                new RateLimitBucket($"runner:org:{organizationId}:day", plan.RequestRunsPerDay, _day),
            ],
            time.GetUtcNow(),
            ct);
        return new RunLimitDecision(decision.Allowed, decision.RetryAfter);
    }
}

/// <summary>Meter "Pingra.RequestRunner": runs by outcome (response, an error code, rate_limited, invalid). Never a host or a URL.</summary>
public sealed class RequestRunnerMetrics(IMeterFactory meters) : IRequestRunMetrics
{
    public const string MeterName = "Pingra.RequestRunner";

    private readonly Counter<long> _runs = meters.Create(MeterName).CreateCounter<long>(
        "pingra.request_runner.runs", description: "Runs of the request runner, by outcome.");

    public void Ran(string outcome) => _runs.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
