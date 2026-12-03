using Pingra.Domain.Analytics;
using Pingra.Domain.Checks;
using Pingra.Domain.Common;

namespace Pingra.Domain.Tests.Analytics;

public sealed class ChartPlanTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 4, 10, 17, 30, TimeSpan.Zero);

    [Theory]
    [InlineData(null, ChartResolution.Raw, 5 * 60)]
    [InlineData("24h", ChartResolution.Raw, 5 * 60)]
    [InlineData("7d", ChartResolution.Hour, 3600)]
    [InlineData("30d", ChartResolution.Day, 86400)]
    [InlineData("90d", ChartResolution.Day, 86400)]
    public void Named_ranges_pick_their_resolution(string? range, ChartResolution resolution, int stepSeconds)
    {
        var plan = ChartPlan.For(range, null, null, _now);
        Assert.Equal((resolution, TimeSpan.FromSeconds(stepSeconds), _now), (plan.Resolution, plan.Step, plan.To));
        Assert.InRange(plan.Buckets().Count, 1, ChartPlan.MaxPoints);
    }

    public static TheoryData<int> Minutes() =>
        [1, 59, 60, 299, 300, 301, 1500, 1501, 2879, 2880, 2881, 4500, 4501, 12 * 1440, 12 * 1440 + 1, 89 * 1440, 299 * 1440];

    /// <summary>Never more than the cap, whatever the period, also with partial buckets at both ends.</summary>
    [Theory]
    [MemberData(nameof(Minutes))]
    public void No_period_has_more_points_than_the_cap(int minutes)
    {
        foreach (var offset in new[] { 0, 7, 59 })
        {
            var to = _now.AddMinutes(-offset).AddSeconds(-13);
            var plan = ChartPlan.For(null, to.AddMinutes(-minutes), to, _now);
            var buckets = plan.Buckets();
            Assert.InRange(buckets.Count, 1, ChartPlan.MaxPoints);
            Assert.True(buckets[0] <= plan.From && buckets[^1] < plan.To, $"{plan}");
            Assert.All(buckets.Zip(buckets.Skip(1)), p => Assert.True(p.Second > p.First));
        }
    }

    [Theory]
    [InlineData(60 * 47, 0, ChartResolution.Raw)] // short and recent
    [InlineData(60 * 49, 0, ChartResolution.Hour)] // longer than 2 days
    [InlineData(60, 7 * 1440, ChartResolution.Hour)] // short, but raw results may be gone
    [InlineData(60 * 24 * 11, 0, ChartResolution.Hour)]
    [InlineData(60 * 24 * 12, 0, ChartResolution.Hour)] // exactly the limit
    [InlineData(60 * 24 * 13, 0, ChartResolution.Day)]
    [InlineData(60, 100 * 1440, ChartResolution.Day)] // short, but hourly rollups are gone
    public void The_resolution_depends_on_length_and_age(int minutes, int ageMinutes, ChartResolution expected)
    {
        var to = _now.AddMinutes(-ageMinutes);
        Assert.Equal(expected, ChartPlan.For(null, to.AddMinutes(-minutes), to, _now).Resolution);
    }

    [Fact]
    public void Buckets_follow_whole_hours_and_days_in_UTC()
    {
        var hours = ChartPlan.For("7d", null, null, _now);
        Assert.Equal(new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero), hours.Buckets()[0]);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero), hours.Buckets()[^1]);
        Assert.Equal(169, hours.Buckets().Count);
        var days = ChartPlan.For("30d", null, null, _now);
        Assert.Equal((31, new DateTimeOffset(2026, 11, 4, 0, 0, 0, TimeSpan.Zero)), (days.Buckets().Count, days.DataFrom));
        var raw = ChartPlan.For("24h", null, null, _now);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero), raw.Buckets()[0]);
    }

    [Fact]
    public void The_end_is_never_in_the_future() =>
        Assert.Equal(_now, ChartPlan.For(null, _now.AddHours(-1), _now.AddDays(1), _now).To);

    [Theory]
    [InlineData("1y", null, null, "range", "invalid_value")]
    [InlineData("24h", -60, 0, "range", "invalid_value")]
    [InlineData(null, -60, null, "to", "required")]
    [InlineData(null, null, 0, "from", "required")]
    [InlineData(null, 0, -60, "from", "invalid_value")]
    [InlineData(null, 60, 120, "from", "invalid_value")] // entirely in the future
    [InlineData(null, -300 * 1440, 0, "to", "out_of_range")]
    public void Wrong_input_has_stable_codes(string? range, int? fromMinutes, int? toMinutes, string field, string code)
    {
        var error = Assert.Throws<DomainException>(() => ChartPlan.For(
            range, fromMinutes is { } f ? _now.AddMinutes(f) : null, toMinutes is { } t ? _now.AddMinutes(t) : null, _now));
        Assert.Contains((field, code), error.Errors.Select(e => (e.Field, e.Code)));
    }
}

public sealed class ChartFiguresTests
{
    private static readonly Guid _monitor = Guid.CreateVersion7();
    private static readonly DateTimeOffset _hour = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    private static RollupSample Sample(bool success, int? ms, CheckErrorType? error = null) => new(_monitor, _hour, success, ms, error);

    [Fact]
    public void Raw_figures_are_exact_and_leave_out_faults_of_pingra()
    {
        var samples = new[]
        {
            Sample(true, 10), Sample(true, 20), Sample(true, 30), Sample(false, 40, CheckErrorType.UnexpectedStatus),
            Sample(false, null, CheckErrorType.Timeout), Sample(false, 5000, CheckErrorType.InternalError),
        };
        Assert.Equal(new ChartFigures(5, 2, 60.0, 25.0, 20, 40, 40), ChartFigures.FromSamples(samples));
    }

    [Fact]
    public void Nothing_counted_is_no_data_and_not_a_hundred_percent()
    {
        Assert.Equal(ChartFigures.Empty, ChartFigures.FromSamples([]));
        Assert.Equal(new ChartFigures(0, 0, null, null, null, null, null), ChartFigures.FromSamples([Sample(false, 1, CheckErrorType.InternalError)]));
        Assert.Equal(ChartFigures.Empty, ChartFigures.FromRollups([]));
    }

    [Fact]
    public void Figures_of_rollups_add_up_like_those_of_the_raw_results()
    {
        var random = new Random(3);
        var samples = Enumerable.Range(0, 24 * 30).Select(i => new RollupSample(
            _monitor, _hour.AddMinutes(2 * i), i % 9 != 0, random.Next(5, 900), i % 9 != 0 ? null : CheckErrorType.Tls)).ToList();
        var hours = samples.GroupBy(s => RollupSchedule.HourOf(s.CheckedAt))
            .Select(g => CheckRollup.ForHour(Guid.Empty, _monitor, g.Key, g, _hour)).ToList();
        var (raw, rolled) = (ChartFigures.FromSamples(samples), ChartFigures.FromRollups(hours));
        Assert.Equal((raw.Checks, raw.Failures, raw.UptimePercent, raw.AverageMs), (rolled.Checks, rolled.Failures, rolled.UptimePercent, rolled.AverageMs));
        foreach (var (exact, estimate) in new[] { (raw.P50Ms, rolled.P50Ms), (raw.P95Ms, rolled.P95Ms), (raw.P99Ms, rolled.P99Ms) })
        {
            Assert.InRange(estimate!.Value, exact!.Value * (1 - LatencyHistogram.MaxRelativeError) - 1, exact.Value * (1 + LatencyHistogram.MaxRelativeError) + 1);
        }
    }
}
