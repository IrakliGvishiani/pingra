using Pingra.Domain.Common;

namespace Pingra.Domain.Analytics;

public enum ChartResolution
{
    /// <summary>Raw results, grouped into buckets of a few minutes.</summary>
    Raw,
    Hour,
    Day,
}

/// <summary>
/// The period of a chart and how finely it is shown. Short and recent periods come from raw results, longer ones from
/// hourly or daily rollups, and never more than <see cref="MaxPoints"/> points.
/// </summary>
public sealed record ChartPlan(DateTimeOffset From, DateTimeOffset To, ChartResolution Resolution, TimeSpan Step)
{
    public const int MaxPoints = 300;

    /// <summary>The longest period that can be asked for. With partial days at both ends it still has at most 300 points.</summary>
    public static readonly TimeSpan MaxSpan = TimeSpan.FromDays(299);

    /// <summary>Raw results are kept at least 7 days by every plan. A day of margin.</summary>
    public static readonly TimeSpan RawAvailable = TimeSpan.FromDays(6);

    /// <summary>Hourly rollups are kept 90 days. A day of margin.</summary>
    public static readonly TimeSpan HoursAvailable = TimeSpan.FromDays(89);

    private static readonly TimeSpan _rawSpan = TimeSpan.FromDays(2);
    private static readonly TimeSpan _hourSpan = TimeSpan.FromDays(12);
    private static readonly TimeSpan[] _rawSteps =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1)];

    private static readonly Dictionary<string, TimeSpan> _ranges = new(StringComparer.Ordinal)
    {
        ["24h"] = TimeSpan.FromHours(24),
        ["7d"] = TimeSpan.FromDays(7),
        ["30d"] = TimeSpan.FromDays(30),
        ["90d"] = TimeSpan.FromDays(90),
    };

    public static IReadOnlyCollection<string> Ranges => _ranges.Keys;

    /// <summary>
    /// A named range ending now, or a custom period. The end is never later than now. Throws field errors with stable
    /// codes when the input does not make sense.
    /// </summary>
    public static ChartPlan For(string? range, DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now)
    {
        var errors = new List<FieldError>();
        DateTimeOffset start, end;
        if (from is null && to is null)
        {
            var name = string.IsNullOrEmpty(range) ? "24h" : range;
            if (!_ranges.TryGetValue(name, out var length))
            {
                throw DomainException.Invalid(new FieldError("range", ErrorCodes.InvalidValue, $"Must be one of {string.Join(", ", _ranges.Keys)}."));
            }

            (start, end) = (now - length, now);
        }
        else
        {
            if (range is not null)
            {
                errors.Add(new FieldError("range", ErrorCodes.InvalidValue, "Either a range or from and to."));
            }

            if (from is null || to is null)
            {
                errors.Add(new FieldError(from is null ? "from" : "to", ErrorCodes.Required, "From and to belong together."));
            }

            FieldRules.ThrowIfAny(errors);
            end = to!.Value > now ? now : to.Value;
            start = from!.Value;
            if (start >= end)
            {
                errors.Add(new FieldError("from", ErrorCodes.InvalidValue, "From must be before to, and before now."));
            }
            else if (end - start > MaxSpan)
            {
                errors.Add(new FieldError("to", ErrorCodes.OutOfRange, $"At most {MaxSpan.TotalDays:0} days."));
            }

            FieldRules.ThrowIfAny(errors);
        }

        return Choose(start.ToUniversalTime(), end.ToUniversalTime(), now);
    }

    /// <summary>The starts of all buckets, also of those without data, so that gaps stay visible.</summary>
    public IReadOnlyList<DateTimeOffset> Buckets()
    {
        var buckets = new List<DateTimeOffset>();
        for (var start = BucketOf(From); start < To; start = Next(start))
        {
            buckets.Add(start);
        }

        return buckets;
    }

    /// <summary>The bucket that a time falls into.</summary>
    public DateTimeOffset BucketOf(DateTimeOffset time) => Resolution switch
    {
        ChartResolution.Hour => RollupSchedule.HourOf(time),
        ChartResolution.Day => RollupSchedule.DayOf(time),
        _ => new DateTimeOffset(time.UtcTicks - (time.UtcTicks % Step.Ticks), TimeSpan.Zero),
    };

    /// <summary>Where the data of the first bucket starts: buckets are whole, also the first one.</summary>
    public DateTimeOffset DataFrom => BucketOf(From);

    private DateTimeOffset Next(DateTimeOffset start) => Resolution is ChartResolution.Day ? start.AddDays(1) : start + Step;

    private static ChartPlan Choose(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now)
    {
        var span = to - from;
        var age = now - from;
        if (span <= _rawSpan && age <= RawAvailable)
        {
            var step = _rawSteps.First(s => Count(from, to, s) <= MaxPoints);
            return new ChartPlan(from, to, ChartResolution.Raw, step);
        }

        if (span <= _hourSpan && age <= HoursAvailable)
        {
            return new ChartPlan(from, to, ChartResolution.Hour, TimeSpan.FromHours(1));
        }

        return new ChartPlan(from, to, ChartResolution.Day, TimeSpan.FromDays(1));
    }

    /// <summary>Buckets of a step between two times, counting partial ones at both ends.</summary>
    private static long Count(DateTimeOffset from, DateTimeOffset to, TimeSpan step) =>
        ((to.UtcTicks - 1) / step.Ticks) - (from.UtcTicks / step.Ticks) + 1;
}

/// <summary>Figures of one bucket or of a whole chart. Null where there is nothing to compute from.</summary>
public sealed record ChartFigures(int Checks, int Failures, double? UptimePercent, double? AverageMs, int? P50Ms, int? P95Ms, int? P99Ms)
{
    public static ChartFigures Empty { get; } = new(0, 0, null, null, null, null, null);

    /// <summary>Exact, from raw results (nearest rank).</summary>
    public static ChartFigures FromSamples(IReadOnlyCollection<RollupSample> samples)
    {
        var counted = samples.Where(s => Uptime.Counts(s.ErrorType)).ToList();
        var successes = counted.Count(s => s.Success);
        var times = counted.Where(s => s.ResponseMs is not null).Select(s => s.ResponseMs!.Value).Order().ToList();
        int? Rank(int percent) => times.Count == 0 ? null : times[(int)((((long)times.Count * percent) + 99) / 100) - 1];
        return new ChartFigures(
            counted.Count,
            counted.Count - successes,
            Uptime.Percent(successes, counted.Count),
            times.Count == 0 ? null : Math.Round(times.Average(), 1),
            Rank(50),
            Rank(95),
            Rank(99));
    }

    /// <summary>From rollups: counts add up, percentiles come from the merged histogram (ADR 0014).</summary>
    public static ChartFigures FromRollups(IReadOnlyCollection<CheckRollup> rollups)
    {
        var histogram = new LatencyHistogram();
        int? min = null, max = null;
        foreach (var rollup in rollups)
        {
            histogram.Merge(LatencyHistogram.FromCounts(rollup.Histogram));
            min = rollup.LatencyMinMs is { } low && (min is null || low < min) ? low : min;
            max = rollup.LatencyMaxMs is { } high && (max is null || high > max) ? high : max;
        }

        var counted = rollups.Sum(r => r.Counted);
        var successes = rollups.Sum(r => r.Successes);
        var latencyCount = rollups.Sum(r => r.LatencyCount);
        return new ChartFigures(
            counted,
            counted - successes,
            Uptime.Percent(successes, counted),
            latencyCount == 0 ? null : Math.Round((double)rollups.Sum(r => r.LatencySumMs) / latencyCount, 1),
            histogram.Percentile(50, min, max),
            histogram.Percentile(95, min, max),
            histogram.Percentile(99, min, max));
    }
}
