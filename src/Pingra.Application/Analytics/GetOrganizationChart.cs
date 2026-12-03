using Pingra.Domain.Analytics;

namespace Pingra.Application.Analytics;

/// <summary>
/// The summary of all monitors of the organization for the Overview. From hourly rollups also for short periods: raw
/// results of all monitors would be too many to read for a page that everybody opens.
/// </summary>
public sealed class GetOrganizationChart(IChartSource source, TimeProvider timeProvider)
{
    public async Task<OrganizationChartDto> ExecuteAsync(string? range, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var plan = ChartPlan.For(range, from, to, timeProvider.GetUtcNow());
        var granularity = plan.Resolution is ChartResolution.Day ? RollupGranularity.Day : RollupGranularity.Hour;
        var start = granularity is RollupGranularity.Day ? RollupSchedule.DayOf(plan.From) : RollupSchedule.HourOf(plan.From);
        var rollups = await source.ReadRollupsAsync(null, granularity, start, plan.To, ct);
        var byMonitor = rollups.ToLookup(r => r.MonitorId);
        var monitors = (await source.ListMonitorsAsync(ct))
            .Select(m => (m, figures: ChartFigures.FromRollups([.. byMonitor[m.Id]])))
            .Select(x => new MonitorUptimeDto(x.m.Id, x.m.Name, x.figures.Checks, x.figures.UptimePercent))
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();
        var incidents = await source.ReadIncidentsAsync(null, plan.From, plan.To, int.MaxValue, ct);
        return new OrganizationChartDto(
            plan.From, plan.To, granularity.ToString(), ChartSummaryDto.Of(ChartFigures.FromRollups(rollups)), monitors, incidents.Count);
    }
}
