using Pingra.Domain.Analytics;

namespace Pingra.Application.Analytics;

/// <summary>One bucket of a chart. Without counted checks every figure is null: a gap, not a zero.</summary>
public sealed record ChartPointDto(
    DateTimeOffset Start, int Checks, int Failures, double? UptimePercent, double? AverageMs, int? P50Ms, int? P95Ms, int? P99Ms)
{
    public static ChartPointDto Of(DateTimeOffset start, ChartFigures f) =>
        new(start, f.Checks, f.Failures, f.UptimePercent, f.AverageMs, f.P50Ms, f.P95Ms, f.P99Ms);
}

public sealed record ChartSummaryDto(int Checks, int Failures, double? UptimePercent, double? AverageMs, int? P50Ms, int? P95Ms, int? P99Ms)
{
    public static ChartSummaryDto Of(ChartFigures f) => new(f.Checks, f.Failures, f.UptimePercent, f.AverageMs, f.P50Ms, f.P95Ms, f.P99Ms);
}

/// <summary>An incident that overlaps the period. ResolvedAt is null while it is open.</summary>
public sealed record IncidentMarkerDto(Guid Id, Guid MonitorId, DateTimeOffset StartedAt, DateTimeOffset? ResolvedAt, string Cause);

/// <summary>
/// Resolution is Raw, Hour or Day; StepSeconds is the length of a bucket. Points cover whole buckets from the bucket of From,
/// so the first one can start before From. The summary covers [From, To) for raw results and the same whole buckets for
/// rollups. Percentiles of rollups are estimates (ADR 0014).
/// </summary>
public sealed record MonitorChartDto(
    DateTimeOffset From,
    DateTimeOffset To,
    string Resolution,
    int StepSeconds,
    ChartSummaryDto Summary,
    IReadOnlyList<ChartPointDto> Points,
    IReadOnlyList<IncidentMarkerDto> Incidents,
    bool IncidentsTruncated);

public sealed record MonitorUptimeDto(Guid Id, string Name, int Checks, double? UptimePercent);

/// <summary>The Overview: one summary over all monitors, and each monitor on its own. Always from rollups.</summary>
public sealed record OrganizationChartDto(
    DateTimeOffset From,
    DateTimeOffset To,
    string Resolution,
    ChartSummaryDto Summary,
    IReadOnlyList<MonitorUptimeDto> Monitors,
    int Incidents);

/// <summary>Subject to the tenant query filters. Null monitor: all monitors of the organization.</summary>
public interface IChartSource
{
    Task<IReadOnlyList<RollupSample>> ReadSamplesAsync(Guid monitorId, DateTimeOffset from, DateTimeOffset to, int max, CancellationToken ct);

    Task<IReadOnlyList<CheckRollup>> ReadRollupsAsync(
        Guid? monitorId, RollupGranularity granularity, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    /// <summary>Incidents that started before the end and were open at some time after the start, the newest first.</summary>
    Task<IReadOnlyList<IncidentMarkerDto>> ReadIncidentsAsync(Guid? monitorId, DateTimeOffset from, DateTimeOffset to, int max, CancellationToken ct);

    Task<IReadOnlyList<(Guid Id, string Name)>> ListMonitorsAsync(CancellationToken ct);
}
