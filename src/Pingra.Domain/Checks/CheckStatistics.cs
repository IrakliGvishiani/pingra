namespace Pingra.Domain.Checks;

/// <summary>One result, as far as statistics need it.</summary>
public sealed record CheckSample(bool Success, int? ResponseMs, CheckErrorType? ErrorType);

/// <summary>
/// Figures about a set of results. Faults of Pingra say nothing about the target, so they are left out. Null means that
/// there is nothing to calculate from.
/// </summary>
public sealed record CheckStatistics(
    int Total, int Failures, double? UptimePercent, double? AverageMs, int? MinMs, int? MaxMs, int? P95Ms)
{
    public static CheckStatistics Of(IEnumerable<CheckSample> samples)
    {
        var counted = samples.Where(s => Analytics.Uptime.Counts(s.ErrorType)).ToList();
        var failures = counted.Count(s => !s.Success);
        var times = counted.Where(s => s.ResponseMs is not null).Select(s => s.ResponseMs!.Value).Order().ToList();
        return new CheckStatistics(
            counted.Count,
            failures,
            Analytics.Uptime.Percent(counted.Count - failures, counted.Count),
            times.Count == 0 ? null : Math.Round(times.Average(), 1),
            times.Count == 0 ? null : times[0],
            times.Count == 0 ? null : times[^1],
            times.Count == 0 ? null : NearestRank(times, 95));
    }

    /// <summary>The smallest value that is not exceeded by the given percentage of the values.</summary>
    private static int NearestRank(List<int> sorted, int percent) => sorted[(((sorted.Count * percent) + 99) / 100) - 1];
}
