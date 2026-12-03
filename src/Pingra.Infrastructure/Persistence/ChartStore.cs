using Microsoft.EntityFrameworkCore;
using Pingra.Application.Analytics;
using Pingra.Domain.Analytics;

namespace Pingra.Infrastructure.Persistence;

internal sealed class ChartStore(PingraDbContext db) : IChartSource
{
    public async Task<IReadOnlyList<RollupSample>> ReadSamplesAsync(
        Guid monitorId, DateTimeOffset from, DateTimeOffset to, int max, CancellationToken ct) =>
        await db.CheckResults.AsNoTracking()
            .Where(r => r.MonitorId == monitorId && r.CheckedAt >= from && r.CheckedAt < to)
            .OrderByDescending(r => r.CheckedAt)
            .Take(max)
            .Select(r => new RollupSample(r.MonitorId, r.CheckedAt, r.Success, r.ResponseMs, r.ErrorType))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CheckRollup>> ReadRollupsAsync(
        Guid? monitorId, RollupGranularity granularity, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await db.CheckRollups.AsNoTracking()
            .Where(r => r.Granularity == granularity && r.BucketStart >= from && r.BucketStart < to)
            .Where(r => monitorId == null || r.MonitorId == monitorId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<IncidentMarkerDto>> ReadIncidentsAsync(
        Guid? monitorId, DateTimeOffset from, DateTimeOffset to, int max, CancellationToken ct) =>
        await db.Incidents.AsNoTracking()
            .Where(i => i.StartedAt < to && (i.ResolvedAt == null || i.ResolvedAt >= from))
            .Where(i => monitorId == null || i.MonitorId == monitorId)
            .OrderByDescending(i => i.StartedAt)
            .Take(max)
            .Select(i => new IncidentMarkerDto(i.Id, i.MonitorId, i.StartedAt, i.ResolvedAt, i.Cause.ToString()))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<(Guid Id, string Name)>> ListMonitorsAsync(CancellationToken ct) =>
        (await db.Monitors.AsNoTracking().Select(m => new { m.Id, Name = m.Name.Value }).ToListAsync(ct)).Select(m => (m.Id, m.Name)).ToList();
}
