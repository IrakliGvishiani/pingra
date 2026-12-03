using Pingra.Domain.Checks;
using Pingra.Domain.Common;

namespace Pingra.Domain.Analytics;

/// <summary>
/// Counts of response times in fixed buckets (ADR 0014). Buckets are the same everywhere, so hours add up to days, and
/// a percentile is taken from the bucket in which its rank falls.
/// </summary>
public sealed class LatencyHistogram
{
    /// <summary>The largest relative error of a percentile, from the width of a bucket.</summary>
    public const double MaxRelativeError = 0.075;

    private const double Growth = 1.15;
    private const int Ceiling = 60_000;

    private readonly int[] _counts;

    public LatencyHistogram() => _counts = new int[BucketCount];

    private LatencyHistogram(int[] counts) => _counts = counts;

    /// <summary>Lower bounds in milliseconds: bucket 0 is [0, 1), bucket i is [Bounds[i-1], Bounds[i]), the last one has no end.</summary>
    public static IReadOnlyList<int> Bounds { get; } = CreateBounds();

    public static int BucketCount => Bounds.Count + 1;

    public IReadOnlyList<int> Counts => _counts;

    public int Total => _counts.Sum();

    public static LatencyHistogram FromCounts(IReadOnlyList<int> counts) =>
        counts.Count == BucketCount
            ? new LatencyHistogram([.. counts])
            : throw new ArgumentException($"A histogram has {BucketCount} buckets.", nameof(counts));

    public static int BucketOf(int ms)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ms);
        var index = ((List<int>)Bounds).BinarySearch(ms);
        return index >= 0 ? index + 1 : ~index;
    }

    /// <summary>The smallest and the largest whole value of a bucket. The last one ends at int.MaxValue.</summary>
    public static (int Low, int High) RangeOf(int bucket) =>
        (bucket == 0 ? 0 : Bounds[bucket - 1], bucket < Bounds.Count ? Bounds[bucket] - 1 : int.MaxValue);

    public void Add(int ms) => _counts[BucketOf(ms)]++;

    public void Merge(LatencyHistogram other)
    {
        for (var i = 0; i < _counts.Length; i++)
        {
            _counts[i] += other._counts[i];
        }
    }

    /// <summary>
    /// The nearest-rank percentile, estimated as the middle of its bucket and kept within the smallest and largest value
    /// that were seen. Null without values.
    /// </summary>
    public int? Percentile(int percent, int? min, int? max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(percent, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        var total = Total;
        if (total == 0)
        {
            return null;
        }

        var rank = (int)(((long)total * percent + 99) / 100);
        var seen = 0;
        for (var bucket = 0; bucket < _counts.Length; bucket++)
        {
            seen += _counts[bucket];
            if (seen >= rank)
            {
                var (low, high) = RangeOf(bucket);
                var middle = high == int.MaxValue ? low : low + ((high - low) / 2);
                return Math.Clamp(middle, min ?? middle, max ?? middle);
            }
        }

        throw new InvalidOperationException("The rank is beyond the counts.");
    }

    private static List<int> CreateBounds()
    {
        var bounds = new List<int>();
        for (var bound = 1; bounds.Count == 0 || bounds[^1] <= Ceiling; bound = Math.Max(bound + 1, (int)Math.Ceiling(bound * Growth)))
        {
            bounds.Add(bound);
        }

        return bounds;
    }
}

/// <summary>
/// The uptime of a period: the share of successful checks among the checks that count (docs/spec.md 6.5). Null when none
/// counts, and never rounded up to 100 while something failed.
/// </summary>
public static class Uptime
{
    public static double? Percent(int successes, int counted)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(successes, counted);
        if (counted == 0)
        {
            return null;
        }

        var percent = Math.Round(100.0 * successes / counted, 2);
        return successes < counted ? Math.Min(percent, 99.99) : percent;
    }

    /// <summary>Faults of Pingra say nothing about the target, so they do not count.</summary>
    public static bool Counts(CheckErrorType? error) => error?.ConcernsTarget() ?? true;
}

/// <summary>One raw result, as far as a rollup needs it.</summary>
public sealed record RollupSample(Guid MonitorId, DateTimeOffset CheckedAt, bool Success, int? ResponseMs, CheckErrorType? ErrorType);

public enum RollupGranularity
{
    Hour,
    Day,
}

/// <summary>
/// What the results of one monitor in one hour or one day add up to. Made from raw results (hours) or from hours (days),
/// and replaced completely when it is computed again, so computing twice changes nothing.
/// </summary>
public sealed class CheckRollup : ITenantEntity
{
    private Dictionary<string, int> _errors = [];
    private int[] _histogram = [];

    private CheckRollup()
    {
    }

    public Guid MonitorId { get; private set; }

    public Guid OrganizationId { get; private set; }

    public RollupGranularity Granularity { get; private set; }

    /// <summary>The start of the hour or day, in UTC.</summary>
    public DateTimeOffset BucketStart { get; private set; }

    /// <summary>All results, also the faults of Pingra.</summary>
    public int Total { get; private set; }

    /// <summary>The results that count for the uptime.</summary>
    public int Counted { get; private set; }

    public int Successes { get; private set; }

    public int Failures { get; private set; }

    /// <summary>Failed results by error type, also those that do not count.</summary>
    public IReadOnlyDictionary<string, int> Errors => _errors;

    /// <summary>Counted results with a response time.</summary>
    public int LatencyCount { get; private set; }

    public long LatencySumMs { get; private set; }

    public int? LatencyMinMs { get; private set; }

    public int? LatencyMaxMs { get; private set; }

    /// <summary>Counts by the buckets of <see cref="LatencyHistogram"/>.</summary>
    public IReadOnlyList<int> Histogram => _histogram;

    public DateTimeOffset UpdatedAt { get; private set; }

    public double? UptimePercent => Uptime.Percent(Successes, Counted);

    public double? AverageMs => LatencyCount == 0 ? null : Math.Round((double)LatencySumMs / LatencyCount, 1);

    public int? Percentile(int percent) => LatencyHistogram.FromCounts(_histogram).Percentile(percent, LatencyMinMs, LatencyMaxMs);

    public static CheckRollup ForHour(
        Guid organizationId, Guid monitorId, DateTimeOffset hour, IEnumerable<RollupSample> samples, DateTimeOffset now)
    {
        if (RollupSchedule.HourOf(hour) != hour)
        {
            throw new ArgumentException("An hour starts at a full hour.", nameof(hour));
        }

        var rollup = New(organizationId, monitorId, RollupGranularity.Hour, hour, now);
        var histogram = new LatencyHistogram();
        foreach (var sample in samples)
        {
            if (sample.MonitorId != monitorId || RollupSchedule.HourOf(sample.CheckedAt) != hour)
            {
                throw new ArgumentException("A result of another monitor or hour.", nameof(samples));
            }

            rollup.Add(sample, histogram);
        }

        rollup._histogram = [.. histogram.Counts];
        return rollup;
    }

    public static CheckRollup ForDay(
        Guid organizationId, Guid monitorId, DateTimeOffset day, IEnumerable<CheckRollup> hours, DateTimeOffset now)
    {
        if (RollupSchedule.DayOf(day) != day)
        {
            throw new ArgumentException("A day starts at midnight UTC.", nameof(day));
        }

        var rollup = New(organizationId, monitorId, RollupGranularity.Day, day, now);
        var histogram = new LatencyHistogram();
        foreach (var hour in hours)
        {
            if (hour.MonitorId != monitorId || hour.Granularity is not RollupGranularity.Hour || RollupSchedule.DayOf(hour.BucketStart) != day)
            {
                throw new ArgumentException("An hour of another monitor or day.", nameof(hours));
            }

            rollup.Total += hour.Total;
            rollup.Counted += hour.Counted;
            rollup.Successes += hour.Successes;
            rollup.Failures += hour.Failures;
            foreach (var (type, count) in hour._errors)
            {
                rollup._errors[type] = rollup._errors.GetValueOrDefault(type) + count;
            }

            rollup.LatencyCount += hour.LatencyCount;
            rollup.LatencySumMs += hour.LatencySumMs;
            rollup.LatencyMinMs = Min(rollup.LatencyMinMs, hour.LatencyMinMs);
            rollup.LatencyMaxMs = Max(rollup.LatencyMaxMs, hour.LatencyMaxMs);
            histogram.Merge(LatencyHistogram.FromCounts(hour._histogram));
        }

        rollup._histogram = [.. histogram.Counts];
        return rollup;
    }

    /// <summary>Takes the figures of a new computation of the same monitor and period.</summary>
    public void ReplaceWith(CheckRollup computed)
    {
        if ((computed.MonitorId, computed.Granularity, computed.BucketStart) != (MonitorId, Granularity, BucketStart))
        {
            throw new ArgumentException("A rollup of another monitor or period.", nameof(computed));
        }

        (Total, Counted, Successes, Failures) = (computed.Total, computed.Counted, computed.Successes, computed.Failures);
        _errors = new Dictionary<string, int>(computed._errors);
        (LatencyCount, LatencySumMs, LatencyMinMs, LatencyMaxMs) = (computed.LatencyCount, computed.LatencySumMs, computed.LatencyMinMs, computed.LatencyMaxMs);
        _histogram = [.. computed._histogram];
        UpdatedAt = computed.UpdatedAt;
    }

    public override string ToString() => $"{Granularity} rollup of {MonitorId} at {BucketStart:O}";

    private static CheckRollup New(Guid organizationId, Guid monitorId, RollupGranularity granularity, DateTimeOffset start, DateTimeOffset now) => new()
    {
        OrganizationId = organizationId,
        MonitorId = monitorId,
        Granularity = granularity,
        BucketStart = start,
        UpdatedAt = now,
        _histogram = new int[LatencyHistogram.BucketCount],
    };

    private static int? Min(int? a, int? b) => a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);

    private static int? Max(int? a, int? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

    private void Add(RollupSample sample, LatencyHistogram histogram)
    {
        Total++;
        if (!sample.Success && sample.ErrorType is { } error)
        {
            _errors[error.ToString()] = _errors.GetValueOrDefault(error.ToString()) + 1;
        }

        if (!Uptime.Counts(sample.ErrorType))
        {
            return;
        }

        Counted++;
        if (sample.Success)
        {
            Successes++;
        }
        else
        {
            Failures++;
        }

        if (sample.ResponseMs is { } ms)
        {
            LatencyCount++;
            LatencySumMs += ms;
            LatencyMinMs = Min(LatencyMinMs, ms);
            LatencyMaxMs = Max(LatencyMaxMs, ms);
            histogram.Add(ms);
        }
    }
}

/// <summary>A period of raw results to roll up: [From, To).</summary>
public sealed record RollupBatch(DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// Which results are rolled up when. Everything before the watermark is rolled up. Each run computes again from one
/// trailing period before it, so results that are written late still count; raw results are deleted only before that.
/// </summary>
public sealed record RollupSchedule
{
    public RollupSchedule(TimeSpan Settle, TimeSpan Trailing, int HoursPerBatch)
    {
        if (Settle < TimeSpan.Zero || Trailing < Settle || HoursPerBatch < 1)
        {
            throw new ArgumentException("Settle >= 0, Trailing >= Settle and at least one hour for each batch.");
        }

        this.Settle = Settle;
        this.Trailing = Trailing;
        this.HoursPerBatch = HoursPerBatch;
    }

    /// <summary>How long a result may take to be written after its time.</summary>
    public TimeSpan Settle { get; }

    /// <summary>How far back every run computes again.</summary>
    public TimeSpan Trailing { get; }

    public int HoursPerBatch { get; }

    public static DateTimeOffset HourOf(DateTimeOffset time)
    {
        var utc = time.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    public static DateTimeOffset DayOf(DateTimeOffset time)
    {
        var utc = time.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>The next period, or null when the watermark is current or there is nothing yet.</summary>
    public RollupBatch? NextBatch(DateTimeOffset? watermark, DateTimeOffset? earliest, DateTimeOffset now)
    {
        // Whole seconds: the watermark is stored with less precision than a DateTimeOffset has.
        var end = WholeSeconds(now - Settle);
        var from = watermark is { } mark ? HourOf(mark - Trailing) : earliest is { } first ? HourOf(first) : (DateTimeOffset?)null;
        if (from is null || (watermark is { } current && current >= end))
        {
            return null;
        }

        // New hours after the watermark, on top of the trailing ones before it, so that every batch moves forward.
        var to = (watermark is { } start ? HourOf(start) : from.Value).AddHours(HoursPerBatch);
        return new RollupBatch(from.Value, to < end ? to : end);
    }

    private static DateTimeOffset WholeSeconds(DateTimeOffset time) => new(time.UtcTicks - (time.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);

    /// <summary>Raw results before this time will never be computed again. Null as long as nothing was rolled up.</summary>
    public DateTimeOffset? RawDeletableBefore(DateTimeOffset? watermark) => watermark is { } mark ? HourOf(mark - Trailing) : null;
}
