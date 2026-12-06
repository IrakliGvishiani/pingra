using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Pingra.Infrastructure.Health;

public sealed class HealthOptions
{
    public const string SectionName = "Health";

    /// <summary>A heartbeat older than this counts as missing. Workers beat every 15 seconds ("Worker:Heartbeat").</summary>
    [System.ComponentModel.DataAnnotations.Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan WorkerHeartbeatMaxAge { get; set; } = TimeSpan.FromSeconds(90);
}

/// <summary>Age of a heartbeat, for the health checks of both hosts.</summary>
internal static class HeartbeatAge
{
    public static IReadOnlyDictionary<string, object> Data(TimeSpan age) =>
        new Dictionary<string, object> { ["ageSeconds"] = Math.Round(age.TotalSeconds, 1) };
}

/// <summary>For the API: is any worker alive? Degraded, not unhealthy, when not: the API itself still works.</summary>
public sealed class WorkerHeartbeatHealthCheck(WorkerHeartbeats heartbeats, IOptions<HealthOptions> options, TimeProvider time) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (await heartbeats.NewestAsync(cancellationToken) is not { } newest)
        {
            return HealthCheckResult.Degraded("No worker has reported");
        }

        var age = time.GetUtcNow() - newest;
        return age <= options.Value.WorkerHeartbeatMaxAge
            ? HealthCheckResult.Healthy("A worker reported recently", HeartbeatAge.Data(age))
            : HealthCheckResult.Degraded("The newest worker heartbeat is too old", data: HeartbeatAge.Data(age));
    }
}

/// <summary>A heartbeat that this process wrote, and when.</summary>
public sealed class OwnHeartbeat
{
    private long _lastBeatTicks = -1;

    public DateTimeOffset? LastBeat
    {
        get => Interlocked.Read(ref _lastBeatTicks) is var ticks and >= 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    }

    public void Beat(DateTimeOffset at) => Interlocked.Exchange(ref _lastBeatTicks, at.UtcTicks);
}

/// <summary>For the Worker: ready only while its own heartbeat reaches the database.</summary>
public sealed class OwnHeartbeatHealthCheck(OwnHeartbeat own, IOptions<HealthOptions> options, TimeProvider time) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (own.LastBeat is not { } last)
        {
            return Task.FromResult(new HealthCheckResult(context.Registration.FailureStatus, "No heartbeat yet"));
        }

        var age = time.GetUtcNow() - last;
        return Task.FromResult(age <= options.Value.WorkerHeartbeatMaxAge
            ? HealthCheckResult.Healthy("The heartbeat reaches the database", HeartbeatAge.Data(age))
            : new HealthCheckResult(context.Registration.FailureStatus, "The heartbeat is too old", data: HeartbeatAge.Data(age)));
    }
}
