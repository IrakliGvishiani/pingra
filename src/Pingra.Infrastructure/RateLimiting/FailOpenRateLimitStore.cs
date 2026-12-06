using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Pingra.Infrastructure.RateLimiting;

/// <summary>Counters for Part C's exporter: requests refused by policy, and decisions made without Redis.</summary>
public sealed class RateLimitMetrics
{
    public const string MeterName = "Pingra.RateLimiting";

    private readonly Counter<long> _rejections;
    private readonly Counter<long> _fallbacks;

    public RateLimitMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _rejections = meter.CreateCounter<long>("pingra.rate_limit.rejections", description: "Requests answered with 429, by policy.");
        _fallbacks = meter.CreateCounter<long>(
            "pingra.rate_limit.store_fallbacks", description: "Decisions made in process because Redis could not be reached.");
    }

    public void Rejected(string policy) => _rejections.Add(1, new KeyValuePair<string, object?>("policy", policy));

    public void FellBack() => _fallbacks.Add(1);
}

/// <summary>
/// Fail open, but not unlimited (ADR 0019): when Redis cannot answer, the request is decided by a bucket in this process with the
/// same limits. Each instance then limits on its own, so a client can get up to N times the limit with N instances, and the API
/// stays available. Cancellation and programming errors are not treated as an outage.
/// </summary>
public sealed class FailOpenRateLimitStore(
    IRateLimitStore primary, IRateLimitStore fallback, RateLimitMetrics metrics, ILogger<FailOpenRateLimitStore> logger) : IRateLimitStore
{
    private int _failing;

    public async Task<RateLimitDecision> TakeAsync(IReadOnlyList<RateLimitBucket> buckets, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            var decision = await primary.TakeAsync(buckets, now, ct);
            if (Interlocked.Exchange(ref _failing, 0) == 1)
            {
                logger.LogInformation("Rate limiting uses Redis again");
            }

            return decision;
        }
        catch (Exception error) when (error is RedisException or TimeoutException && !ct.IsCancellationRequested)
        {
            metrics.FellBack();
            // Once per outage, not once per request.
            if (Interlocked.Exchange(ref _failing, 1) == 0)
            {
                logger.LogWarning("Rate limiting falls back to this process: Redis is unavailable ({Error})", error.GetType().Name);
            }

            return await fallback.TakeAsync(buckets, now, ct);
        }
    }
}
