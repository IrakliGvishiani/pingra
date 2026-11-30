namespace Pingra.Domain.Checks;

/// <summary>One result, as far as statistics need it.</summary>
public sealed record CheckSample(bool Success, int? ResponseMs, CheckErrorType? ErrorType);

/// <summary>
/// Figures about a set of results. Internal errors say nothing about the target, so they are left out. Null means that
/// there is nothing to calculate from.
/// </summary>
public sealed record CheckStatistics(
    int Total, int Failures, double? UptimePercent, double? AverageMs, int? MinMs, int? MaxMs, int? P95Ms)
{
    public static CheckStatistics Of(IEnumerable<CheckSample> samples)
    {
        var counted = samples.Where(s => s.ErrorType is not CheckErrorType.InternalError).ToList();
        var failures = counted.Count(s => !s.Success);
        var times = counted.Where(s => s.ResponseMs is not null).Select(s => s.ResponseMs!.Value).Order().ToList();
        return new CheckStatistics(
            counted.Count,
            failures,
            counted.Count == 0 ? null : Uptime(counted.Count, failures),
            times.Count == 0 ? null : Math.Round(times.Average(), 1),
            times.Count == 0 ? null : times[0],
            times.Count == 0 ? null : times[^1],
            times.Count == 0 ? null : NearestRank(times, 95));
    }

    /// <summary>Two decimals, and never rounded up to 100 when something failed.</summary>
    private static double Uptime(int total, int failures)
    {
        var percent = Math.Round(100.0 * (total - failures) / total, 2);
        return failures > 0 ? Math.Min(percent, 99.99) : percent;
    }

    /// <summary>The smallest value that is not exceeded by the given percentage of the values.</summary>
    private static int NearestRank(List<int> sorted, int percent) => sorted[(((sorted.Count * percent) + 99) / 100) - 1];
}
