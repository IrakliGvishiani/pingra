using System.Globalization;
using Pingra.Domain.Analytics;
using Pingra.Domain.Checks;

namespace Pingra.Domain.Tests.Analytics;

public sealed class LatencyHistogramTests
{
    [Fact]
    public void Bounds_are_increasing_integers_from_one_to_beyond_a_minute()
    {
        var bounds = LatencyHistogram.Bounds;
        Assert.Equal(1, bounds[0]);
        Assert.True(bounds[^1] > 60_000);
        Assert.All(bounds.Zip(bounds.Skip(1)), p => Assert.True(p.Second > p.First));
        Assert.All(bounds.Zip(bounds.Skip(1)), p => Assert.True(p.Second <= Math.Max(p.First + 1, Math.Ceiling(p.First * 1.15))));
        Assert.True(LatencyHistogram.BucketCount is > 60 and < 120, $"{LatencyHistogram.BucketCount} buckets");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(59_999, -1)]
    [InlineData(int.MaxValue, -1)]
    public void Every_value_has_a_bucket(int ms, int expected)
    {
        var index = LatencyHistogram.BucketOf(ms);
        Assert.Equal(expected == -1 ? LatencyHistogram.BucketOf(ms) : expected, index);
        Assert.InRange(index, 0, LatencyHistogram.BucketCount - 1);
        var (low, high) = LatencyHistogram.RangeOf(index);
        Assert.True(ms >= low && (ms <= high || index == LatencyHistogram.BucketCount - 1), $"{ms} in [{low}, {high}]");
    }

    [Fact]
    public void Negative_values_are_refused() => Assert.Throws<ArgumentOutOfRangeException>(() => LatencyHistogram.BucketOf(-1));

    public static TheoryData<int> Seeds() => [1, 2, 3, 4, 5];

    /// <summary>The bound of the ADR: at most 7.5 % away from the exact nearest-rank percentile.</summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Percentiles_are_within_the_documented_error(int seed)
    {
        var random = new Random(seed);
        var values = Enumerable.Range(0, 2000).Select(_ => (int)Math.Exp(random.NextDouble() * 10)).ToList();
        var histogram = new LatencyHistogram();
        values.ForEach(histogram.Add);
        var sorted = values.Order().ToList();
        foreach (var percent in new[] { 50, 90, 95, 99 })
        {
            var exact = sorted[(((sorted.Count * percent) + 99) / 100) - 1];
            var estimate = histogram.Percentile(percent, sorted[0], sorted[^1])!.Value;
            Assert.True(
                Math.Abs(estimate - exact) <= Math.Max(1, exact * LatencyHistogram.MaxRelativeError),
                $"p{percent}: {estimate} for {exact}");
        }
    }

    [Fact]
    public void Merging_hours_gives_the_histogram_of_the_day()
    {
        var random = new Random(7);
        var day = new LatencyHistogram();
        var merged = new LatencyHistogram();
        for (var hour = 0; hour < 24; hour++)
        {
            var part = new LatencyHistogram();
            for (var i = 0; i < 100; i++)
            {
                var ms = random.Next(0, 5000 * (hour + 1));
                part.Add(ms);
                day.Add(ms);
            }

            merged.Merge(LatencyHistogram.FromCounts(part.Counts));
        }

        Assert.Equal(day.Counts, merged.Counts);
        Assert.Equal(2400, merged.Total);
        Assert.Equal(day.Percentile(95, 0, 120_000), merged.Percentile(95, 0, 120_000));
    }

    [Fact]
    public void Small_values_are_exact_and_estimates_stay_within_min_and_max()
    {
        var histogram = new LatencyHistogram();
        foreach (var ms in new[] { 3, 3, 4, 7 })
        {
            histogram.Add(ms);
        }

        Assert.Equal(3, histogram.Percentile(50, 3, 7));
        Assert.Equal(7, histogram.Percentile(100, 3, 7));
        var big = new LatencyHistogram();
        big.Add(100_000);
        Assert.Equal(100_000, big.Percentile(99, 100_000, 100_000));
        Assert.Null(new LatencyHistogram().Percentile(95, null, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void A_percentile_is_between_1_and_100(int percent) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new LatencyHistogram().Percentile(percent, null, null));

    [Fact]
    public void Counts_of_another_layout_are_refused() =>
        Assert.Throws<ArgumentException>(() => LatencyHistogram.FromCounts(new int[LatencyHistogram.BucketCount + 1]));
}

public sealed class UptimeTests
{
    [Theory]
    [InlineData(0, 0, null)]
    [InlineData(10, 10, 100.0)]
    [InlineData(10, 9, 90.0)]
    [InlineData(100_000, 99_999, 99.99)] // never rounded up to 100 while something failed
    [InlineData(3, 1, 33.33)]
    public void Uptime_is_successes_of_the_counted_checks(int counted, int successes, double? expected) =>
        Assert.Equal(expected, Uptime.Percent(successes, counted));

    [Fact]
    public void More_successes_than_checks_is_a_bug() => Assert.Throws<ArgumentOutOfRangeException>(() => Uptime.Percent(2, 1));
}

public sealed class CheckRollupTests
{
    private static readonly Guid _monitor = Guid.CreateVersion7();
    private static readonly Guid _organization = Guid.CreateVersion7();
    private static readonly DateTimeOffset _hour = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private static RollupSample Ok(int ms, int minute = 0) => new(_monitor, _hour.AddMinutes(minute), true, ms, null);

    private static RollupSample Failed(CheckErrorType type, int? ms = null) => new(_monitor, _hour.AddMinutes(1), false, ms, type);

    [Fact]
    public void An_hour_counts_successes_failures_and_faults_of_pingra_apart()
    {
        var rollup = CheckRollup.ForHour(_organization, _monitor, _hour, [
            Ok(100), Ok(300), Failed(CheckErrorType.UnexpectedStatus, 20), Failed(CheckErrorType.Timeout),
            Failed(CheckErrorType.InternalError), Failed(CheckErrorType.ConfigurationError, 5),
        ], _hour.AddHours(2));

        Assert.Equal((RollupGranularity.Hour, _hour, 6, 4, 2, 2), (rollup.Granularity, rollup.BucketStart, rollup.Total, rollup.Counted, rollup.Successes, rollup.Failures));
        Assert.Equal(50.0, rollup.UptimePercent);
        Assert.Equal(
            "ConfigurationError=1,InternalError=1,Timeout=1,UnexpectedStatus=1",
            string.Join(',', rollup.Errors.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}={e.Value}")));

        // Latency of counted checks with an answer, like the statistics of raw results.
        Assert.Equal((3, 420L, 20, 300), (rollup.LatencyCount, rollup.LatencySumMs, rollup.LatencyMinMs, rollup.LatencyMaxMs));
        Assert.Equal(140.0, rollup.AverageMs);
        Assert.Equal(3, rollup.Histogram.Sum());
        Assert.Equal(_organization, rollup.OrganizationId);
    }

    [Fact]
    public void An_hour_takes_only_its_own_monitor_and_hour()
    {
        Assert.Throws<ArgumentException>(() => CheckRollup.ForHour(_organization, _monitor, _hour, [Ok(1, minute: 60)], _hour));
        Assert.Throws<ArgumentException>(() => CheckRollup.ForHour(
            _organization, _monitor, _hour, [new RollupSample(Guid.CreateVersion7(), _hour, true, 1, null)], _hour));
        Assert.Throws<ArgumentException>(() => CheckRollup.ForHour(_organization, _monitor, _hour.AddMinutes(1), [], _hour));
    }

    [Fact]
    public void A_day_is_the_sum_of_its_hours()
    {
        var hours = Enumerable.Range(0, 24).Select(h => CheckRollup.ForHour(
            _organization,
            _monitor,
            _hour.Date.AddHours(h) is var start ? new DateTimeOffset(start, TimeSpan.Zero) : default,
            [new(_monitor, new DateTimeOffset(_hour.Date.AddHours(h), TimeSpan.Zero), h % 4 != 0, 10 * (h + 1), h % 4 != 0 ? null : CheckErrorType.Dns)],
            _hour)).ToList();
        var day = CheckRollup.ForDay(_organization, _monitor, new DateTimeOffset(_hour.Date, TimeSpan.Zero), hours, _hour);

        Assert.Equal((RollupGranularity.Day, 24, 24, 18, 6), (day.Granularity, day.Total, day.Counted, day.Successes, day.Failures));
        Assert.Equal(6, day.Errors["Dns"]);
        Assert.Equal((24, 3000L, 10, 240), (day.LatencyCount, day.LatencySumMs, day.LatencyMinMs, day.LatencyMaxMs));
        Assert.Equal(hours.Sum(h => h.Histogram.Sum()), day.Histogram.Sum());
        Assert.Equal(75.0, day.UptimePercent);
    }

    [Fact]
    public void A_day_takes_only_hours_of_its_monitor_and_day()
    {
        var day = new DateTimeOffset(_hour.Date, TimeSpan.Zero);
        var other = CheckRollup.ForHour(_organization, _monitor, day.AddDays(1), [], _hour);
        Assert.Throws<ArgumentException>(() => CheckRollup.ForDay(_organization, _monitor, day, [other], _hour));
        Assert.Throws<ArgumentException>(() => CheckRollup.ForDay(_organization, _monitor, day.AddHours(1), [], _hour));
    }

    [Fact]
    public void Recomputing_replaces_everything_but_the_key()
    {
        var first = CheckRollup.ForHour(_organization, _monitor, _hour, [Ok(100)], _hour);
        var second = CheckRollup.ForHour(_organization, _monitor, _hour, [Ok(100), Failed(CheckErrorType.Tls)], _hour.AddMinutes(5));
        first.ReplaceWith(second);
        Assert.Equal((2, 1, 1, _hour.AddMinutes(5)), (first.Total, first.Successes, first.Failures, first.UpdatedAt));
        Assert.Equal(1, first.Errors["Tls"]);
        Assert.Throws<ArgumentException>(() => first.ReplaceWith(CheckRollup.ForHour(_organization, _monitor, _hour.AddHours(1), [], _hour)));
    }

    [Fact]
    public void An_hour_without_counted_checks_has_no_uptime_and_no_latency()
    {
        var rollup = CheckRollup.ForHour(_organization, _monitor, _hour, [Failed(CheckErrorType.InternalError, 5)], _hour);
        Assert.Equal((1, 0, (double?)null, (int?)null, (double?)null), (rollup.Total, rollup.Counted, rollup.UptimePercent, rollup.LatencyMinMs, rollup.AverageMs));
        Assert.Null(rollup.Percentile(95));
    }
}

public sealed class RollupWindowTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 3, 10, 17, 30, TimeSpan.Zero);
    private static readonly RollupSchedule _schedule = new(Settle: TimeSpan.FromMinutes(2), Trailing: TimeSpan.FromHours(1), HoursPerBatch: 6);

    [Fact]
    public void A_regular_run_recomputes_from_the_hour_before_the_watermark()
    {
        var watermark = new DateTimeOffset(2026, 12, 3, 10, 5, 0, TimeSpan.Zero);
        var batch = _schedule.NextBatch(watermark, null, _now)!;
        Assert.Equal((new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), _now.AddMinutes(-2)), (batch.From, batch.To));
    }

    [Fact]
    public void A_backfill_starts_at_the_hour_of_the_earliest_result_and_goes_in_batches()
    {
        var earliest = _now.AddDays(-2).AddMinutes(13);
        var batch = _schedule.NextBatch(null, earliest, _now)!;
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), batch.From);
        Assert.Equal(batch.From.AddHours(6), batch.To);
        var next = _schedule.NextBatch(batch.To, earliest, _now)!;
        Assert.Equal((batch.To.AddHours(-1), batch.To.AddHours(6)), (next.From, next.To));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 60)]
    [InlineData(1, 300)]
    [InlineData(6, 60)]
    [InlineData(2, 1440)]
    public void Every_batch_moves_the_watermark_forward(int hoursPerBatch, int trailingMinutes)
    {
        var schedule = new RollupSchedule(TimeSpan.Zero, TimeSpan.FromMinutes(trailingMinutes), hoursPerBatch);
        DateTimeOffset? watermark = null;
        for (var i = 0; i < 100 && schedule.NextBatch(watermark, _now.AddDays(-3), _now) is { } batch; i++)
        {
            Assert.True(watermark is null || batch.To > watermark, $"stuck at {watermark:O}");
            watermark = batch.To;
        }

        Assert.Equal(_now, watermark);
    }

    /// <summary>PostgreSQL keeps microseconds. A watermark read back must still count as caught up.</summary>
    [Fact]
    public void A_watermark_that_was_stored_and_read_back_is_caught_up()
    {
        var now = _now.AddTicks(1234567);
        var last = _schedule.NextBatch(_now.AddMinutes(-30), null, now)!;
        var stored = new DateTimeOffset(last.To.Ticks - (last.To.Ticks % 10), TimeSpan.Zero);
        Assert.Null(_schedule.NextBatch(stored, null, now));
        Assert.Equal(0, last.To.Ticks % TimeSpan.TicksPerSecond);
    }

    /// <summary>
    /// Two runs a short time apart, like RollupRun: each works off batches up to its own start. The first one left the
    /// watermark at its start minus Settle. What the second one has to do depends on the hours, not on the minutes.
    /// </summary>
    [Theory]
    [InlineData("2026-12-05T14:30:00Z", "2026-12-05T14:31:00Z", 1)] // in the middle of an hour
    [InlineData("2026-12-05T14:59:59Z", "2026-12-05T15:00:01Z", 1)] // runs on both sides of the hour, watermarks before it
    [InlineData("2026-12-05T15:01:59Z", "2026-12-05T15:02:01Z", 2)] // watermarks on both sides of the hour
    [InlineData("2026-12-05T15:01:00Z", "2026-12-05T15:02:00Z", 1)] // the new watermark exactly on the hour
    [InlineData("2026-12-05T15:02:00Z", "2026-12-05T15:03:00Z", 1)] // the old watermark exactly on the hour
    [InlineData("2026-12-06T00:01:59Z", "2026-12-06T00:02:01Z", 2)] // watermarks on both sides of midnight
    public void A_run_shortly_after_another_one_needs_one_batch_per_hour_its_new_minutes_touch(string firstRun, string secondRun, int expected)
    {
        var schedule = new RollupSchedule(Settle: TimeSpan.FromMinutes(2), Trailing: TimeSpan.FromHours(1), HoursPerBatch: 1);
        DateTimeOffset? watermark = DateTimeOffset.Parse(firstRun, CultureInfo.InvariantCulture) - schedule.Settle;
        var until = DateTimeOffset.Parse(secondRun, CultureInfo.InvariantCulture);
        var batches = 0;
        for (; batches < 100 && schedule.NextBatch(watermark, null, until) is { } batch; batches++)
        {
            watermark = batch.To;
        }

        Assert.Equal(expected, batches);
        Assert.Equal(until - schedule.Settle, watermark);
        Assert.Null(schedule.NextBatch(watermark, null, until));
    }

    [Fact]
    public void Nothing_to_do_without_results_or_when_the_watermark_is_current()
    {
        Assert.Null(_schedule.NextBatch(null, null, _now));
        Assert.Null(_schedule.NextBatch(_now.AddMinutes(-2), null, _now));
        Assert.Null(_schedule.NextBatch(_now, null, _now));
    }

    [Fact]
    public void The_safe_limit_for_deleting_raw_results_is_below_every_recomputation()
    {
        var watermark = new DateTimeOffset(2026, 12, 3, 10, 5, 0, TimeSpan.Zero);
        var limit = _schedule.RawDeletableBefore(watermark)!.Value;
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), limit);
        Assert.True(limit <= _schedule.NextBatch(watermark, null, _now)!.From);
        Assert.Null(_schedule.RawDeletableBefore(null));
    }

    [Fact]
    public void Hours_and_days_are_cut_in_UTC()
    {
        var local = new DateTimeOffset(2026, 12, 3, 1, 30, 0, TimeSpan.FromHours(5));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero), RollupSchedule.HourOf(local));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), RollupSchedule.DayOf(local));
    }

    [Fact]
    public void Settings_have_to_make_sense()
    {
        Assert.Throws<ArgumentException>(() => new RollupSchedule(TimeSpan.FromHours(2), TimeSpan.FromHours(1), 6));
        Assert.Throws<ArgumentException>(() => new RollupSchedule(TimeSpan.Zero, TimeSpan.FromHours(1), 0));
    }
}
