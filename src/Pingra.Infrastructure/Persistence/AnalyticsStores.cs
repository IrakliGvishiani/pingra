using Microsoft.EntityFrameworkCore;
using Pingra.Application.Analytics;
using Pingra.Domain.Alerts;
using Pingra.Domain.Analytics;
using Pingra.Domain.Incidents;

namespace Pingra.Infrastructure.Persistence;

/// <summary>Every statement is one atomic update, so two workers never both get the lease.</summary>
internal sealed class JobLeaseStore(PingraDbContext db) : IJobLeases
{
    public async Task<bool> TryAcquireAsync(string job, string owner, DateTimeOffset now, TimeSpan lease, CancellationToken ct) =>
        await db.WorkerJobs
            .Where(j => j.Name == job && (j.LeaseUntil == null || j.LeaseUntil <= now || j.LeaseOwner == owner))
            .ExecuteUpdateAsync(set => set.SetProperty(j => j.LeaseOwner, owner).SetProperty(j => j.LeaseUntil, now + lease), ct) == 1;

    public Task ReleaseAsync(string job, string owner, CancellationToken ct) =>
        db.WorkerJobs
            .Where(j => j.Name == job && j.LeaseOwner == owner)
            .ExecuteUpdateAsync(set => set.SetProperty(j => j.LeaseOwner, (string?)null).SetProperty(j => j.LeaseUntil, (DateTimeOffset?)null), ct);

    public Task<DateTimeOffset?> ReadWatermarkAsync(string job, CancellationToken ct) =>
        db.WorkerJobs.Where(j => j.Name == job).Select(j => j.Watermark).SingleAsync(ct);

    public async Task<bool> AdvanceWatermarkAsync(string job, string owner, DateTimeOffset watermark, DateTimeOffset now, CancellationToken ct) =>
        await db.WorkerJobs
            .Where(j => j.Name == job && j.LeaseOwner == owner && j.LeaseUntil > now)
            .ExecuteUpdateAsync(
                set => set.SetProperty(j => j.Watermark, j => j.Watermark == null || j.Watermark < watermark ? watermark : j.Watermark), ct) == 1;
}

internal sealed class RollupStore(PingraDbContext db) : IRollupSource, IRollups
{
    public async Task<IReadOnlyList<RollupSample>> ReadAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await db.CheckResults.AsNoTracking()
            .Where(r => r.CheckedAt >= from && r.CheckedAt < to)
            .Select(r => new RollupSample(r.MonitorId, r.CheckedAt, r.Success, r.ResponseMs, r.ErrorType))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CheckRollup>> FindAsync(
        RollupGranularity granularity, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await db.CheckRollups.Where(r => r.Granularity == granularity && r.BucketStart >= from && r.BucketStart < to).ToListAsync(ct);

    public void Add(CheckRollup rollup) => db.CheckRollups.Add(rollup);
}

/// <summary>Bounded deletes: the ids of one batch, then the rows with these ids. Tenant kinds go through the query filters.</summary>
internal sealed class RetentionStore(PingraDbContext db) : IRetentionStore
{
    public async Task<int> DeleteBatchAsync(RetentionTarget target, DateTimeOffset before, int limit, CancellationToken ct) => target switch
    {
        RetentionTarget.RawResults => await Batch(db.CheckResults.Where(r => r.CheckedAt < before).OrderBy(r => r.CheckedAt).Select(r => r.Id), limit, ids => db.CheckResults.Where(r => ids.Contains(r.Id)), ct),
        RetentionTarget.HourlyRollups => await Rollups(RollupGranularity.Hour, before, limit, ct),
        RetentionTarget.DailyRollups => await Rollups(RollupGranularity.Day, before, limit, ct),
        RetentionTarget.TerminalDeliveries => await Batch(Terminal(before, test: false), limit, ids => db.AlertDeliveries.Where(d => ids.Contains(d.Id)), ct),
        RetentionTarget.TestDeliveries => await Batch(Terminal(before, test: true), limit, ids => db.AlertDeliveries.Where(d => ids.Contains(d.Id)), ct),
        RetentionTarget.ResolvedIncidents => await Batch(Resolved(before), limit, ids => db.Incidents.Where(i => ids.Contains(i.Id)), ct),
        RetentionTarget.RefreshTokens => await Batch(db.RefreshTokens.Where(t => t.ExpiresAt < before).Select(t => t.Id), limit, ids => db.RefreshTokens.Where(t => ids.Contains(t.Id)), ct),
        RetentionTarget.OneTimeTokens => await Batch(db.OneTimeTokens.Where(t => t.ExpiresAt < before).Select(t => t.Id), limit, ids => db.OneTimeTokens.Where(t => ids.Contains(t.Id)), ct),
        RetentionTarget.RequestRuns => await Batch(db.RequestRuns.Where(r => r.RanAt < before).OrderBy(r => r.RanAt).Select(r => r.Id), limit, ids => db.RequestRuns.Where(r => ids.Contains(r.Id)), ct),
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

    public Task<int> CountAsync(RetentionTarget target, DateTimeOffset before, CancellationToken ct) => target switch
    {
        RetentionTarget.RawResults => db.CheckResults.CountAsync(r => r.CheckedAt < before, ct),
        RetentionTarget.HourlyRollups => db.CheckRollups.CountAsync(r => r.Granularity == RollupGranularity.Hour && r.BucketStart < before, ct),
        RetentionTarget.DailyRollups => db.CheckRollups.CountAsync(r => r.Granularity == RollupGranularity.Day && r.BucketStart < before, ct),
        RetentionTarget.TerminalDeliveries => Terminal(before, test: false).CountAsync(ct),
        RetentionTarget.TestDeliveries => Terminal(before, test: true).CountAsync(ct),
        RetentionTarget.ResolvedIncidents => Resolved(before).CountAsync(ct),
        RetentionTarget.RefreshTokens => db.RefreshTokens.CountAsync(t => t.ExpiresAt < before, ct),
        RetentionTarget.OneTimeTokens => db.OneTimeTokens.CountAsync(t => t.ExpiresAt < before, ct),
        RetentionTarget.RequestRuns => db.RequestRuns.CountAsync(r => r.RanAt < before, ct),
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

    private static async Task<int> Batch<TKey, TRow>(
        IQueryable<TKey> candidates, int limit, Func<List<TKey>, IQueryable<TRow>> rows, CancellationToken ct)
    {
        var ids = await candidates.Take(limit).ToListAsync(ct);
        return ids.Count == 0 ? 0 : await rows(ids).ExecuteDeleteAsync(ct);
    }

    private async Task<int> Rollups(RollupGranularity granularity, DateTimeOffset before, int limit, CancellationToken ct)
    {
        var keys = await db.CheckRollups
            .Where(r => r.Granularity == granularity && r.BucketStart < before)
            .OrderBy(r => r.BucketStart)
            .Select(r => new { r.MonitorId, r.BucketStart })
            .Take(limit)
            .ToListAsync(ct);
        if (keys.Count == 0)
        {
            return 0;
        }

        var last = keys.Max(k => k.BucketStart);
        var monitors = keys.Select(k => k.MonitorId).Distinct().ToList();
        return await db.CheckRollups
            .Where(r => r.Granularity == granularity && r.BucketStart <= last && r.BucketStart < before && monitors.Contains(r.MonitorId))
            .ExecuteDeleteAsync(ct);
    }

    private IQueryable<Guid> Terminal(DateTimeOffset before, bool test) => db.AlertDeliveries
        .Where(d => (d.Status == DeliveryStatus.Sent || d.Status == DeliveryStatus.Dead) && d.CreatedAt < before)
        .Where(d => test ? d.Event == AlertEvent.Test : d.Event != AlertEvent.Test)
        .Select(d => d.Id);

    private IQueryable<Guid> Resolved(DateTimeOffset before) =>
        db.Incidents.Where(i => i.Status == IncidentStatus.Resolved && i.ResolvedAt < before).Select(i => i.Id);
}

