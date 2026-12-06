using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging.Abstractions;
using Pingra.Infrastructure.RateLimiting;
using StackExchange.Redis;

namespace Pingra.Integration.Tests.RateLimiting;

/// <summary>A meter factory of its own, so that a listener sees only the instruments of one test.</summary>
public sealed class TestMeterFactory : IMeterFactory
{
    private readonly List<Meter> _meters = [];

    public Meter Create(MeterOptions options)
    {
        var meter = new Meter(new MeterOptions(options.Name) { Version = options.Version, Tags = options.Tags, Scope = this });
        _meters.Add(meter);
        return meter;
    }

    public void Dispose() => _meters.ForEach(m => m.Dispose());
}

/// <summary>Collects the measurements of one factory's instruments by name and tags.</summary>
public sealed class MeasurementLog : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<(string Name, long Value, string Tags)> _measurements = [];
    private readonly List<(string Name, double Value, string Tags)> _doubles = [];

    public MeasurementLog(IMeterFactory factory)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter.Scope, factory))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            lock (_measurements)
            {
                _measurements.Add((instrument.Name, value, string.Join(',', tags.ToArray().Select(t => $"{t.Key}={t.Value}"))));
            }
        });
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            lock (_measurements)
            {
                _doubles.Add((instrument.Name, value, string.Join(',', tags.ToArray().Select(t => $"{t.Key}={t.Value}"))));
            }
        });
        _listener.Start();
    }

    public long Sum(string name, string tags = "")
    {
        lock (_measurements)
        {
            return _measurements.Where(m => m.Name == name && m.Tags == tags).Sum(m => m.Value);
        }
    }

    /// <summary>The values of an instrument with doubles (histograms, gauges), in the order they came.</summary>
    public IReadOnlyList<double> Values(string name, string tags = "")
    {
        lock (_measurements)
        {
            return [.. _doubles.Where(m => m.Name == name && m.Tags == tags).Select(m => m.Value)];
        }
    }

    /// <summary>Asks the observable instruments (gauges) for their values now.</summary>
    public void Observe() => _listener.RecordObservableInstruments();

    public void Dispose() => _listener.Dispose();
}

public sealed class FailOpenRateLimitStoreTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 12, 5, 14, 30, 0, TimeSpan.Zero);
    private static readonly RateLimitBucket[] _bucket = [new("ip:198.51.100.1", 2, TimeSpan.FromMinutes(1))];

    private readonly TestMeterFactory _meters = new();
    private readonly MeasurementLog _log;

    public FailOpenRateLimitStoreTests() => _log = new MeasurementLog(_meters);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _log.Dispose();
        _meters.Dispose();
    }

    private sealed class Broken(Exception error) : IRateLimitStore
    {
        public int Calls { get; private set; }

        public Task<RateLimitDecision> TakeAsync(IReadOnlyList<RateLimitBucket> buckets, DateTimeOffset now, CancellationToken ct)
        {
            Calls++;
            return Task.FromException<RateLimitDecision>(error);
        }
    }

    private sealed class Counting : IRateLimitStore
    {
        private readonly InMemoryRateLimitStore _inner = new();

        public int Calls { get; private set; }

        public Task<RateLimitDecision> TakeAsync(IReadOnlyList<RateLimitBucket> buckets, DateTimeOffset now, CancellationToken ct)
        {
            Calls++;
            return _inner.TakeAsync(buckets, now, ct);
        }
    }

    private FailOpenRateLimitStore Create(IRateLimitStore primary, IRateLimitStore fallback) =>
        new(primary, fallback, new RateLimitMetrics(_meters), NullLogger<FailOpenRateLimitStore>.Instance);

    [Fact]
    public async Task While_redis_works_the_fallback_is_not_used()
    {
        var primary = new Counting();
        var fallback = new Counting();

        await Create(primary, fallback).TakeAsync(_bucket, _now, Ct);

        Assert.Equal((1, 0), (primary.Calls, fallback.Calls));
        Assert.Equal(0, _log.Sum("pingra.rate_limit.store_fallbacks"));
    }

#pragma warning disable CS0618 // the newer overloads only add flags that do not matter here
    public static TheoryData<Exception> RedisFailures => new()
    {
        new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"),
        new RedisTimeoutException("slow", CommandStatus.Sent),
        new RedisServerException("LOADING"),
    };
#pragma warning restore CS0618

    [Theory]
    [MemberData(nameof(RedisFailures))]
    public async Task When_redis_fails_the_request_is_decided_in_process_with_the_same_limits(Exception failure)
    {
        var store = Create(new Broken(failure), new InMemoryRateLimitStore());

        var decisions = new List<bool>();
        for (var i = 0; i < 3; i++)
        {
            decisions.Add((await store.TakeAsync(_bucket, _now, Ct)).Allowed);
        }

        // Open, but not unlimited: the local bucket still refuses the third request.
        Assert.Equal([true, true, false], decisions);
        Assert.Equal(3, _log.Sum("pingra.rate_limit.store_fallbacks"));
    }

    [Fact]
    public async Task A_cancelled_request_is_not_mistaken_for_a_redis_failure()
    {
        var fallback = new Counting();
        var store = Create(new Broken(new OperationCanceledException()), fallback);

        await Assert.ThrowsAsync<OperationCanceledException>(() => store.TakeAsync(_bucket, _now, Ct));
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task Programming_errors_are_not_hidden()
    {
        var store = Create(new Broken(new InvalidOperationException("bug")), new Counting());

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.TakeAsync(_bucket, _now, Ct));
    }

    [Fact]
    public void Rejections_are_counted_by_policy()
    {
        var metrics = new RateLimitMetrics(_meters);

        metrics.Rejected("auth");
        metrics.Rejected("auth");
        metrics.Rejected("api-key");

        Assert.Equal(2, _log.Sum("pingra.rate_limit.rejections", "policy=auth"));
        Assert.Equal(1, _log.Sum("pingra.rate_limit.rejections", "policy=api-key"));
    }
}
