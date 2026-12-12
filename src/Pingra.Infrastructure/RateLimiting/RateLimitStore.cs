using StackExchange.Redis;

namespace Pingra.Infrastructure.RateLimiting;

/// <summary><see cref="Capacity"/> requests per <see cref="Period"/>, refilled continuously; a full bucket allows a burst of all of them.</summary>
public sealed record RateLimitBucket(string Key, int Capacity, TimeSpan Period)
{
    /// <summary>Keeps the scaled integer arithmetic below 2^53, so Lua's doubles stay exact (ADR 0019).</summary>
    public const int MaxCapacity = 10_000;

    /// <summary>
    /// Where a store keeps the state. Its time is counted in units of 1/capacity milliseconds (<see cref="Gcra"/>), so a state is
    /// only meaningful for the capacity it was written with. When the capacity changes (a plan change, a new setting), the bucket
    /// of the new size starts full instead of misreading the old time as one far in the future.
    /// </summary>
    public string StateKey => $"{Key}:c{Capacity}";
}

/// <summary>The answer for one request. When several buckets were asked, the tightest one speaks.</summary>
public sealed record RateLimitDecision(bool Allowed, int Limit, int Remaining, TimeSpan RetryAfter, TimeSpan ResetAfter);

/// <summary>Takes one request from every bucket, or from none when any of them is empty.</summary>
public interface IRateLimitStore
{
    Task<RateLimitDecision> TakeAsync(IReadOnlyList<RateLimitBucket> buckets, DateTimeOffset now, CancellationToken ct);
}

/// <summary>
/// The generic cell rate algorithm: a token bucket with continuous refill, stored as one number per bucket, the theoretical
/// arrival time (TAT). Times are integers in units of 1/capacity milliseconds, so one request costs exactly
/// <c>period</c> units and no rounding error can creep in at the window boundaries. <see cref="RedisRateLimitStore"/> runs the
/// same arithmetic in Lua; a contract test runs both against the same cases.
/// </summary>
public static class Gcra
{
    /// <summary>Time is counted from here, to keep the numbers small.</summary>
    public static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static long Now(DateTimeOffset now, int capacity) => (long)(now - Epoch).TotalMilliseconds * capacity;

    public static long Interval(RateLimitBucket bucket) => (long)bucket.Period.TotalMilliseconds;

    /// <summary>The state after this request if it is allowed, and whether it is.</summary>
    public static (bool Allowed, long NewTat) Try(long storedTat, long now, long interval, int capacity)
    {
        var tat = Math.Max(storedTat, now);
        var next = tat + interval;
        return (next - now <= capacity * interval, next);
    }

    public static RateLimitDecision Describe(RateLimitBucket bucket, bool allowed, long tat, long now)
    {
        var interval = Interval(bucket);
        var limit = bucket.Capacity * interval;
        var used = Math.Max(tat - now, 0);
        var retry = allowed ? 0 : Math.Max(tat + interval - now - limit, 0);
        return new RateLimitDecision(
            allowed,
            bucket.Capacity,
            (int)Math.Max((limit - used) / interval, 0),
            Milliseconds(retry, bucket.Capacity),
            Milliseconds(used, bucket.Capacity));
    }

    /// <summary>Picks what the client is told: on a refusal the bucket that waits longest, otherwise the one with least left.</summary>
    public static RateLimitDecision Tightest(IReadOnlyList<RateLimitDecision> decisions) =>
        decisions.Any(d => !d.Allowed)
            ? decisions.Where(d => !d.Allowed).MaxBy(d => d.RetryAfter)!
            : decisions.OrderBy(d => d.Remaining).ThenBy(d => d.Limit).First();

    /// <summary>Rounded up, so a client that waits exactly this long is never refused.</summary>
    private static TimeSpan Milliseconds(long units, int capacity) => TimeSpan.FromMilliseconds((units + capacity - 1) / capacity);
}

/// <summary>Per process. The fallback while Redis cannot be reached (ADR 0019), and the store of tests that do not need Redis.</summary>
public sealed class InMemoryRateLimitStore : IRateLimitStore
{
    private const int PruneAbove = 50_000;

    private readonly Dictionary<string, (long Tat, int Capacity)> _tats = new(StringComparer.Ordinal);

    public Task<RateLimitDecision> TakeAsync(IReadOnlyList<RateLimitBucket> buckets, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfZero(buckets.Count);
        lock (_tats)
        {
            var steps = buckets.Select(b =>
            {
                var current = Gcra.Now(now, b.Capacity);
                var stored = _tats.TryGetValue(b.StateKey, out var state) ? state.Tat : current;
                var (allowed, next) = Gcra.Try(stored, current, Gcra.Interval(b), b.Capacity);
                return (Bucket: b, Now: current, Allowed: allowed, Next: next, Stored: stored);
            }).ToList();
            var allowed = steps.All(s => s.Allowed);
            if (allowed)
            {
                Prune(now);
                foreach (var step in steps)
                {
                    _tats[step.Bucket.StateKey] = (step.Next, step.Bucket.Capacity);
                }
            }

            return Task.FromResult(Gcra.Tightest(
                [.. steps.Select(s => Gcra.Describe(s.Bucket, allowed, allowed ? s.Next : Math.Max(s.Stored, s.Now), s.Now))]));
        }
    }

    /// <summary>Forgets buckets that are full again: they are equal to a missing one. Keeps memory bounded under many addresses.</summary>
    private void Prune(DateTimeOffset now)
    {
        if (_tats.Count < PruneAbove)
        {
            return;
        }

        foreach (var key in _tats.Where(t => t.Value.Tat <= Gcra.Now(now, t.Value.Capacity)).Select(t => t.Key).ToList())
        {
            _tats.Remove(key);
        }
    }
}

/// <summary>
/// One Lua script per request, so checking and taking are atomic across all API instances. The time comes from the caller's
/// <see cref="TimeProvider"/> (testable; instances need roughly synchronised clocks, ADR 0019). Each key expires when its
/// bucket would be full again, so idle clients leave nothing behind.
/// </summary>
public sealed class RedisRateLimitStore(IConnectionMultiplexer redis, string prefix) : IRateLimitStore
{
    // KEYS: buckets. ARGV: for each bucket now, interval and capacity. Returns 1/0, then the TAT each bucket has afterwards.
    private const string Script = """
        local n = #KEYS
        local tats = {}
        local allowed = 1
        for i = 1, n do
          local now = tonumber(ARGV[3 * i - 2])
          local interval = tonumber(ARGV[3 * i - 1])
          local capacity = tonumber(ARGV[3 * i])
          local stored = tonumber(redis.call('GET', KEYS[i]) or now)
          local tat = math.max(stored, now)
          tats[i] = tat
          if tat + interval - now > capacity * interval then
            allowed = 0
          end
        end
        local result = { allowed }
        for i = 1, n do
          local now = tonumber(ARGV[3 * i - 2])
          local interval = tonumber(ARGV[3 * i - 1])
          local capacity = tonumber(ARGV[3 * i])
          local tat = tats[i]
          if allowed == 1 then
            tat = tat + interval
            local ttl = math.ceil((tat - now) / capacity) + 1000
            redis.call('SET', KEYS[i], string.format('%.0f', tat), 'PX', ttl)
          end
          result[i + 1] = string.format('%.0f', tat)
        end
        return result
        """;

    public async Task<RateLimitDecision> TakeAsync(IReadOnlyList<RateLimitBucket> buckets, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfZero(buckets.Count);
        if (!redis.IsConnected)
        {
            // Fail at once instead of waiting in the command backlog until the timeout.
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, CommandFlags.None, "Redis is not connected.", null, CommandStatus.Unknown);
        }

        var nows = buckets.Select(b => Gcra.Now(now, b.Capacity)).ToArray();
        var arguments = buckets
            .SelectMany((b, i) => new RedisValue[] { nows[i], Gcra.Interval(b), b.Capacity })
            .ToArray();
        var result = (RedisResult[])(await redis.GetDatabase().ScriptEvaluateAsync(
            Script, [.. buckets.Select(b => (RedisKey)(prefix + b.StateKey))], arguments))!;

        var allowed = (int)result[0] == 1;
        return Gcra.Tightest([.. buckets.Select((b, i) => Gcra.Describe(b, allowed, long.Parse((string)result[i + 1]!, System.Globalization.CultureInfo.InvariantCulture), nows[i]))]);
    }
}
