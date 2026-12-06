using Microsoft.EntityFrameworkCore;
using Pingra.Application.Analytics;
using Pingra.Domain.Alerts;
using Pingra.Infrastructure.Persistence.RowSecurity;

namespace Pingra.Infrastructure.Persistence;

/// <summary>What the outbox holds and how far the rollups got, across all organizations.</summary>
public sealed record OperationalReading(int OutboxDepth, DateTimeOffset? OldestWaiting, DateTimeOffset? RollupWatermark);

/// <summary>
/// Numbers for the gauges of the Worker (C2). Reads across tenants (row level security and the query filters are passed by,
/// ADR 0020) and returns counts and times only, never content.
/// </summary>
public sealed class OperationalReadings(PingraDbContext db, SystemAccess system)
{
    public async Task<OperationalReading> ReadAsync(CancellationToken ct)
    {
        using var _ = system.Open();
        var waiting = db.AlertDeliveries.IgnoreQueryFilters().Where(d => d.Status == DeliveryStatus.Pending || d.Status == DeliveryStatus.Failed);
        var depth = await waiting.CountAsync(ct);
        var oldest = depth == 0 ? null : await waiting.MinAsync(d => (DateTimeOffset?)d.CreatedAt, ct);
        var watermark = await db.WorkerJobs.Where(j => j.Name == JobNames.Rollups).Select(j => j.Watermark).SingleOrDefaultAsync(ct);
        return new OperationalReading(depth, oldest, watermark);
    }
}
