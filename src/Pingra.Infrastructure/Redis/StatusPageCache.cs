using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pingra.Application.StatusPages;
using Pingra.Infrastructure.Persistence;
using StackExchange.Redis;

namespace Pingra.Infrastructure.Redis;

/// <summary>
/// A version per organization in Redis. The Worker moves it when an incident opens or closes, the API when a monitor is
/// paused; cached status pages of the organization are then stale at once (ADR 0016). Redis is only a cache here: when it
/// cannot be reached, the signal is dropped with one warning per outage, and the cache lifetime takes over.
/// </summary>
public sealed class RedisStatusPageVersions(
    IConnectionMultiplexer redis, IOptions<RedisOptions> options, StatusPageSignalMetrics metrics, ILogger<RedisStatusPageVersions> logger)
    : IStatusPageChanges
{
    /// <summary>Far longer than any cached page, so that a version never goes back while a page cached under it lives.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    private readonly RedisOutage _outage = new(logger, "Status page versions");

    public async Task OrganizationChangedAsync(Guid organizationId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!redis.IsConnected)
        {
            metrics.SignalFailed("unreachable");
            _outage.Failed(null);
            return;
        }

        try
        {
            var db = redis.GetDatabase();
            var key = Key(organizationId);
            await db.StringIncrementAsync(key);
            await db.KeyExpireAsync(key, Lifetime);
            _outage.Succeeded();
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            metrics.SignalFailed(e is RedisConnectionException or TimeoutException ? "unreachable" : "error");
            _outage.Failed(e);
        }
    }

    /// <summary>The current version; zero when none was set. Throws when Redis fails, for the cache to decide.</summary>
    internal async Task<long> CurrentAsync(Guid organizationId)
    {
        var value = await redis.GetDatabase().StringGetAsync(Key(organizationId));
        return value.TryParse(out long version) ? version : 0;
    }

    private RedisKey Key(Guid organizationId) => $"{options.Value.KeyPrefix}status:org:{organizationId:N}";
}

/// <summary>
/// Read models of public pages in Redis, shared by all API instances. The key holds the page version (changed by editing the
/// page) and the organization version (changed by the Worker), so both kinds of change are a miss. The entry carries its own
/// end, measured with the TimeProvider; Redis drops it at the same time. Without Redis every visit reads the database.
/// </summary>
public sealed class RedisPublicStatusCache(
    IConnectionMultiplexer redis,
    RedisStatusPageVersions versions,
    IOptions<RedisOptions> options,
    IOptions<PublicStatusOptions> statusOptions,
    TimeProvider timeProvider,
    ILogger<RedisPublicStatusCache> logger) : IPublicStatusCache
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RedisOutage _outage = new(logger, "Status page cache");

    public async Task<PublicStatusPageDto> GetOrAddAsync(PublishedPage page, Func<Task<PublicStatusPageDto>> read)
    {
        var lifetime = TimeSpan.FromSeconds(statusOptions.Value.CacheSeconds);
        if (lifetime <= TimeSpan.Zero)
        {
            return await read();
        }

        if (!redis.IsConnected)
        {
            _outage.Failed(null);
            return await read();
        }

        var now = timeProvider.GetUtcNow();
        RedisKey key;
        try
        {
            key = $"{options.Value.KeyPrefix}status:page:{page.Id:N}:{page.Version}:{await versions.CurrentAsync(page.OrganizationId)}";
            var cached = await redis.GetDatabase().StringGetAsync(key);
            if (cached.HasValue && JsonSerializer.Deserialize<Entry>((string)cached!, Json) is { } entry && entry.ExpiresAt > now)
            {
                _outage.Succeeded();
                return entry.Page;
            }
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            _outage.Failed(e);
            return await read();
        }

        var model = await read();
        try
        {
            await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(new Entry(now + lifetime, model), Json), lifetime);
            _outage.Succeeded();
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            _outage.Failed(e);
        }

        return model;
    }

    private sealed record Entry(DateTimeOffset ExpiresAt, PublicStatusPageDto Page);
}

/// <summary>Meter "Pingra.StatusPages": signals to status pages that were dropped (tag reason: unreachable, error).</summary>
public sealed class StatusPageSignalMetrics
{
    public const string MeterName = "Pingra.StatusPages";

    private readonly Counter<long> _signalFailures;

    public StatusPageSignalMetrics(IMeterFactory meters) =>
        _signalFailures = meters.Create(MeterName).CreateCounter<long>(
            "pingra.status_pages.signal_failures", description: "Status page version bumps that were skipped because Redis failed.");

    public void SignalFailed(string reason) => _signalFailures.Add(1, new KeyValuePair<string, object?>("reason", reason));
}

/// <summary>One warning when Redis starts failing, one information when it works again.</summary>
internal sealed class RedisOutage(ILogger logger, string what)
{
    private int _failing;

    public void Failed(Exception? exception)
    {
        if (Interlocked.Exchange(ref _failing, 1) == 0)
        {
            logger.LogWarning(exception, "{What}: Redis cannot be reached; working without it.", what);
        }
    }

    public void Succeeded()
    {
        if (Interlocked.Exchange(ref _failing, 0) == 1)
        {
            logger.LogInformation("{What}: Redis works again.", what);
        }
    }
}

public static class StatusPageCacheServices
{
    /// <summary>The signal that status pages changed; needs Redis (AddPingraRedis). Used by both hosts.</summary>
    public static IServiceCollection AddPingraStatusPageSignals(this IServiceCollection services)
    {
        services.AddSingleton<StatusPageSignalMetrics>();
        services.AddSingleton<RedisStatusPageVersions>();
        services.AddSingleton<IStatusPageChanges>(sp => sp.GetRequiredService<RedisStatusPageVersions>());
        return services;
    }

    /// <summary>The shared cache of public pages, for the API.</summary>
    public static IServiceCollection AddPingraStatusPageCache(this IServiceCollection services)
    {
        services.AddPingraStatusPageSignals();
        services.AddSingleton<IPublicStatusCache, RedisPublicStatusCache>();
        return services;
    }
}
