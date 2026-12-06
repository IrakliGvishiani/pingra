using Microsoft.EntityFrameworkCore;
using Pingra.Infrastructure.Persistence.RowSecurity;
using Pingra.Application.Checks;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// Raw SQL on purpose: EF has no SKIP LOCKED, and the schedule spans all tenants. It returns ids and times only, so
/// nothing of a tenant can leak past the query filters. The time is a parameter (see ADR 0003 about clock skew).
/// </summary>
internal sealed class LeaseStore(PingraDbContext db, SystemAccess system) : IMonitorLeases, IMonitorLock
{
    /// <summary>On top of the timeout of the check, for reading, writing and waiting for locks.</summary>
    public const int MarginSeconds = 30;

    public async Task<IReadOnlyList<ClaimedMonitor>> ClaimAsync(string workerId, int limit, DateTimeOffset now, CancellationToken ct)
    {
        using var _ = system.Open();
        var claimed = await db.Database.SqlQuery<ClaimedMonitor>(
            $"""
            WITH due AS (
                SELECT id FROM monitors
                WHERE NOT is_paused AND next_run_at <= {now} AND (lease_until IS NULL OR lease_until <= {now})
                ORDER BY next_run_at
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED
            )
            UPDATE monitors AS m
            SET lease_owner = {workerId}, lease_until = {now} + make_interval(secs => m.timeout_seconds + {MarginSeconds})
            FROM due
            WHERE m.id = due.id
            RETURNING m.id, m.organization_id, m.next_run_at
            """).ToListAsync(ct);

        // RETURNING has no order.
        return [.. claimed.OrderBy(m => m.NextRunAt)];
    }

    public async Task<bool> LockAsync(Guid monitorId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM monitors WHERE id = {monitorId} FOR UPDATE""").ToListAsync(ct)).Count == 1;

    public async Task<int> ReleaseAllAsync(string workerId, CancellationToken ct)
    {
        using var _ = system.Open();
        return await db.Database.ExecuteSqlAsync($"UPDATE monitors SET lease_owner = NULL, lease_until = NULL WHERE lease_owner = {workerId}", ct);
    }
}
