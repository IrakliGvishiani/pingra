using Pingra.Application.Monitors;
using Pingra.Domain.Analytics;

namespace Pingra.Application.Analytics;

/// <summary>A chart of one monitor, at the resolution that the period allows (ChartPlan).</summary>
public sealed class GetMonitorChart(IMonitors monitors, IChartSource source, TimeProvider timeProvider)
{
    /// <summary>Two days of checks every 10 seconds, with room.</summary>
    public const int MaxRawSamples = 50_000;

    public const int MaxIncidents = 100;

    public async Task<MonitorChartDto> ExecuteAsync(
        Guid monitorId, string? range, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var plan = ChartPlan.For(range, from, to, timeProvider.GetUtcNow());
        _ = await monitors.FindAsync(monitorId, ct) ?? throw MonitorErrors.NotFound();

        IReadOnlyList<ChartPointDto> points;
        ChartFigures summary;
        if (plan.Resolution is ChartResolution.Raw)
        {
            var samples = await source.ReadSamplesAsync(monitorId, plan.DataFrom, plan.To, MaxRawSamples, ct);
            var buckets = samples.ToLookup(s => plan.BucketOf(s.CheckedAt));
            points = [.. plan.Buckets().Select(b => ChartPointDto.Of(b, ChartFigures.FromSamples([.. buckets[b]])))];
            summary = ChartFigures.FromSamples([.. samples.Where(s => s.CheckedAt >= plan.From)]);
        }
        else
        {
            var granularity = plan.Resolution is ChartResolution.Hour ? RollupGranularity.Hour : RollupGranularity.Day;
            var rollups = await source.ReadRollupsAsync(monitorId, granularity, plan.DataFrom, plan.To, ct);
            var buckets = rollups.ToLookup(r => r.BucketStart);
            points = [.. plan.Buckets().Select(b => ChartPointDto.Of(b, ChartFigures.FromRollups([.. buckets[b]])))];
            summary = ChartFigures.FromRollups(rollups);
        }

        var incidents = await source.ReadIncidentsAsync(monitorId, plan.From, plan.To, MaxIncidents + 1, ct);
        return new MonitorChartDto(
            plan.From,
            plan.To,
            plan.Resolution.ToString(),
            (int)plan.Step.TotalSeconds,
            ChartSummaryDto.Of(summary),
            points,
            [.. incidents.Take(MaxIncidents)],
            incidents.Count > MaxIncidents);
    }
}
