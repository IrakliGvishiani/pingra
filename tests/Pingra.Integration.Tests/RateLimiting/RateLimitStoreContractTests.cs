using Pingra.Infrastructure.RateLimiting;
using Pingra.Integration.Tests.Fixtures;
using StackExchange.Redis;

namespace Pingra.Integration.Tests.RateLimiting;

/// <summary>
/// One contract for every store: the Redis store and the in-process fallback must decide exactly alike (ADR 0019). Time is passed
/// in, so the window math is tested at its exact boundaries without waiting.
/// </summary>
public abstract class RateLimitStoreContract
{
    protected static readonly DateTimeOffset Start = new(2026, 12, 5, 14, 30, 0, TimeSpan.Zero);

    private readonly string _run = Guid.NewGuid().ToString("N");

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract IRateLimitStore Store { get; }

    /// <summary>Three requests per minute: one token every 20 seconds.</summary>
    private RateLimitBucket Bucket(string name = "a", int capacity = 3, int periodSeconds = 60) =>
        new($"{_run}:{name}", capacity, TimeSpan.FromSeconds(periodSeconds));

    private Task<RateLimitDecision> TakeAsync(DateTimeOffset now, params RateLimitBucket[] buckets) => Store.TakeAsync(buckets, now, Ct);

    [Fact]
    public async Task A_full_bucket_allows_its_capacity_and_counts_down()
    {
        var remaining = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            var decision = await TakeAsync(Start, Bucket());
            Assert.True(decision.Allowed);
            Assert.Equal(3, decision.Limit);
            remaining.Add(decision.Remaining);
        }

        Assert.Equal([2, 1, 0], remaining);
        var refused = await TakeAsync(Start, Bucket());
        Assert.False(refused.Allowed);
        Assert.Equal(0, refused.Remaining);
    }

    [Fact]
    public async Task A_refusal_says_when_the_next_token_comes_and_when_the_bucket_is_full()
    {
        for (var i = 0; i < 3; i++)
        {
            await TakeAsync(Start, Bucket());
        }

        var refused = await TakeAsync(Start.AddSeconds(5), Bucket());

        Assert.Equal(TimeSpan.FromSeconds(15), refused.RetryAfter);
        Assert.Equal(TimeSpan.FromSeconds(55), refused.ResetAfter);
    }

    [Fact]
    public async Task One_token_comes_back_after_exactly_period_divided_by_capacity()
    {
        for (var i = 0; i < 3; i++)
        {
            await TakeAsync(Start, Bucket());
        }

        Assert.False((await TakeAsync(Start.AddSeconds(20).AddMilliseconds(-1), Bucket())).Allowed);
        var allowed = await TakeAsync(Start.AddSeconds(20), Bucket());
        Assert.True(allowed.Allowed);
        Assert.Equal(0, allowed.Remaining);
        Assert.False((await TakeAsync(Start.AddSeconds(20), Bucket())).Allowed);
    }

    [Fact]
    public async Task A_bucket_never_holds_more_than_its_capacity()
    {
        await TakeAsync(Start, Bucket());

        var later = await TakeAsync(Start.AddHours(3), Bucket());

        Assert.Equal(2, later.Remaining);
        Assert.Equal(TimeSpan.FromSeconds(20), later.ResetAfter);
        Assert.Equal(TimeSpan.Zero, later.RetryAfter);
    }

    [Fact]
    public async Task A_clock_that_goes_back_adds_nothing()
    {
        for (var i = 0; i < 3; i++)
        {
            await TakeAsync(Start, Bucket());
        }

        Assert.False((await TakeAsync(Start.AddMinutes(-5), Bucket())).Allowed);
        Assert.False((await TakeAsync(Start.AddSeconds(19), Bucket())).Allowed);
        Assert.True((await TakeAsync(Start.AddSeconds(20), Bucket())).Allowed);
    }

    [Fact]
    public async Task Buckets_with_different_keys_are_independent()
    {
        for (var i = 0; i < 3; i++)
        {
            await TakeAsync(Start, Bucket("a"));
        }

        Assert.False((await TakeAsync(Start, Bucket("a"))).Allowed);
        Assert.True((await TakeAsync(Start, Bucket("b"))).Allowed);
    }

    [Fact]
    public async Task Several_buckets_are_taken_together_or_not_at_all()
    {
        var key = Bucket("key", capacity: 5);
        var organization = Bucket("org", capacity: 1);

        var first = await TakeAsync(Start, key, organization);
        var second = await TakeAsync(Start, key, organization);

        Assert.True(first.Allowed);
        Assert.Equal((1, 0), (first.Limit, first.Remaining)); // the tighter bucket speaks
        Assert.False(second.Allowed);
        Assert.Equal((1, TimeSpan.FromMinutes(1)), (second.Limit, second.RetryAfter));

        // The refused request took nothing from the key bucket: four of five are left.
        var alone = await TakeAsync(Start, key);
        Assert.Equal(3, alone.Remaining);
    }

    [Fact]
    public async Task A_refusal_by_several_buckets_waits_for_the_slowest()
    {
        var fast = Bucket("fast", capacity: 1, periodSeconds: 10);
        var slow = Bucket("slow", capacity: 1, periodSeconds: 60);
        await TakeAsync(Start, fast, slow);

        var refused = await TakeAsync(Start, fast, slow);

        Assert.Equal(TimeSpan.FromSeconds(60), refused.RetryAfter);
    }

    [Fact]
    public async Task Fractions_of_a_millisecond_are_rounded_up_so_retry_after_is_never_too_early()
    {
        var bucket = Bucket("odd", capacity: 7, periodSeconds: 60);
        for (var i = 0; i < 7; i++)
        {
            await TakeAsync(Start, bucket);
        }

        var refused = await TakeAsync(Start, bucket);
        Assert.True(refused.RetryAfter >= TimeSpan.FromMilliseconds(60_000.0 / 7), refused.RetryAfter.ToString());
        Assert.True((await TakeAsync(Start + refused.RetryAfter, bucket)).Allowed);
    }

    /// <summary>
    /// A plan change resizes the bucket of an organization (docs/plans.md). The next request is decided by the new size alone: a
    /// bucket of the new size starts full, whatever the old one held. Times are stored per size, so mixing them would be wrong.
    /// </summary>
    [Theory]
    [InlineData(600, 60)]
    [InlineData(3, 2)]
    [InlineData(60, 600)]
    public async Task A_bucket_whose_capacity_changed_is_decided_by_the_new_capacity(int before, int after)
    {
        for (var i = 0; i < before; i++)
        {
            Assert.True((await TakeAsync(Start, Bucket("plan", before))).Allowed);
        }

        var next = await TakeAsync(Start.AddSeconds(1), Bucket("plan", after));

        Assert.True(next.Allowed, $"refused, retry after {next.RetryAfter}");
        Assert.Equal((after, after - 1), (next.Limit, next.Remaining));
        Assert.Equal(TimeSpan.Zero, next.RetryAfter);
    }
}

public sealed class InMemoryRateLimitStoreTests : RateLimitStoreContract
{
    protected override IRateLimitStore Store { get; } = new InMemoryRateLimitStore();
}

[Collection(ApiCollection.Name)]
public sealed class RedisRateLimitStoreTests(ApiFixture fixture) : RateLimitStoreContract, IAsyncLifetime
{
    private ConnectionMultiplexer _redis = null!;

    protected override IRateLimitStore Store => new RedisRateLimitStore(_redis, "test:rl:");

    public async ValueTask InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(fixture.RedisConnectionString);

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    [Fact]
    public async Task State_lives_in_redis_under_the_prefix_and_expires_when_the_bucket_would_be_full()
    {
        var key = $"{Guid.NewGuid():N}";
        await Store.TakeAsync([new RateLimitBucket(key, 3, TimeSpan.FromMinutes(1))], Start, Ct);

        var ttl = await _redis.GetDatabase().KeyTimeToLiveAsync($"test:rl:{key}:c3"); // one state per capacity

        // One token was taken: full again after 20 seconds, plus a small margin.
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromSeconds(19), TimeSpan.FromSeconds(22));
    }

    [Fact]
    public async Task Parallel_requests_never_get_more_than_the_capacity()
    {
        var bucket = new RateLimitBucket($"{Guid.NewGuid():N}", 25, TimeSpan.FromMinutes(1));
        var decisions = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => Store.TakeAsync([bucket], Start, Ct)));

        Assert.Equal(25, decisions.Count(d => d.Allowed));
    }
}
