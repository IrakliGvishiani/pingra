using Microsoft.EntityFrameworkCore;
using Pingra.Infrastructure.Persistence.RowSecurity;
using Pingra.Application.Alerts;
using Pingra.Domain.Alerts;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// Raw SQL on purpose, for the same reasons as <see cref="LeaseStore"/>: EF has no SKIP LOCKED, and the outbox spans all
/// tenants. It returns ids and times only.
/// </summary>
internal sealed class DeliveryLeaseStore(PingraDbContext db, RetrySchedule schedule, SystemAccess system) : IDeliveryLeases, IDeliveryLock
{
    public async Task<IReadOnlyList<ClaimedDelivery>> ClaimAsync(
        string workerId, int limit, DateTimeOffset now, TimeSpan lease, CancellationToken ct)
    {
        using var _ = system.Open();
        await RecordCrashesAsync(now, ct);
        return await db.Database.SqlQuery<ClaimedDelivery>(
            $"""
            WITH due AS (
                SELECT id FROM alert_deliveries
                WHERE status IN ('Pending', 'Failed') AND next_attempt_at <= {now} AND lease_owner IS NULL
                ORDER BY next_attempt_at, id
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED
            )
            UPDATE alert_deliveries AS d
            SET lease_owner = {workerId}, lease_until = {now + lease}
            FROM due
            WHERE d.id = due.id
            RETURNING d.id, d.organization_id, d.lease_until
            """).ToListAsync(ct);
    }

    /// <summary>
    /// A lease that ended without a completion means that its worker died during the attempt. That counts as a failed attempt, and
    /// the next one follows the schedule like after any other failure, so a delivery that kills its worker cannot use up its attempts
    /// in minutes. Rows that a late worker is completing right now are left to it. The rule is the one of
    /// <see cref="AlertDelivery.Complete"/>, here in one statement for all tenants.
    /// </summary>
    private Task<int> RecordCrashesAsync(DateTimeOffset now, CancellationToken ct)
    {
        var delays = schedule.Delays.ToArray();
        return db.Database.ExecuteSqlAsync(
            $"""
            WITH crashed AS (
                SELECT id FROM alert_deliveries
                WHERE status IN ('Pending', 'Failed') AND lease_owner IS NOT NULL AND lease_until <= {now}
                FOR UPDATE SKIP LOCKED
            )
            UPDATE alert_deliveries AS d
            SET attempts = d.attempts + 1, last_error = {SendReasons.Interrupted}, lease_owner = NULL, lease_until = NULL,
                status = CASE WHEN d.attempts + 1 >= {schedule.MaxAttempts} THEN 'Dead' ELSE 'Failed' END,
                next_attempt_at = CASE WHEN d.attempts + 1 >= {schedule.MaxAttempts} THEN d.next_attempt_at
                                       ELSE {now} + ({delays})[d.attempts + 1] END
            FROM crashed
            WHERE d.id = crashed.id
            """,
            ct);
    }

    public async Task<bool> LockAsync(Guid deliveryId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM alert_deliveries WHERE id = {deliveryId} FOR UPDATE""").ToListAsync(ct)).Count == 1;

    public async Task<int> ReleaseAllAsync(string workerId, CancellationToken ct)
    {
        using var _ = system.Open();
        return await db.Database.ExecuteSqlAsync($"UPDATE alert_deliveries SET lease_owner = NULL, lease_until = NULL WHERE lease_owner = {workerId}", ct);
    }
}

internal sealed class DeliveryStore(PingraDbContext db) : IDeliveries
{
    public Task<AlertDelivery?> ReadAsync(Guid id, CancellationToken ct) =>
        db.AlertDeliveries.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<AlertDelivery?> FindAsync(Guid id, CancellationToken ct) => db.AlertDeliveries.FirstOrDefaultAsync(d => d.Id == id, ct);
}
