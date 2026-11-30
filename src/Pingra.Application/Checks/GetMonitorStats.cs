using Pingra.Application.Monitors;
using Pingra.Domain.Checks;
using Pingra.Domain.Common;

namespace Pingra.Application.Checks;

/// <summary>Calculated from the raw results of the range. Longer ranges need the rollups of phase 5.</summary>
public sealed class GetMonitorStats(IMonitors monitors, ICheckResultQueries results, TimeProvider timeProvider)
{
    public const string DefaultRange = "24h";

    /// <summary>More than a monitor can produce in 24 hours, also with a check on request every 10 seconds.</summary>
    public const int MaxSamples = 20_000;

    public async Task<MonitorStatsDto> ExecuteAsync(Guid monitorId, string? range, CancellationToken ct)
    {
        var name = string.IsNullOrEmpty(range) ? DefaultRange : range;
        var length = name switch
        {
            "1h" => TimeSpan.FromHours(1),
            "24h" => TimeSpan.FromHours(24),
            _ => throw new DomainException(
                ErrorKind.Validation, ErrorCodes.RangeNotSupportedYet, "Only the ranges 1h and 24h are available."),
        };

        _ = await monitors.FindAsync(monitorId, ct) ?? throw MonitorErrors.NotFound();
        var to = timeProvider.GetUtcNow();
        var statistics = CheckStatistics.Of(await results.ReadSamplesAsync(monitorId, to - length, MaxSamples, ct));
        return new MonitorStatsDto(
            name,
            to - length,
            to,
            statistics.Total,
            statistics.Failures,
            statistics.UptimePercent,
            statistics.AverageMs,
            statistics.MinMs,
            statistics.MaxMs,
            statistics.P95Ms);
    }
}
