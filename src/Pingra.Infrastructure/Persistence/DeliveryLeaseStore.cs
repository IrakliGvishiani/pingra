using Microsoft.EntityFrameworkCore;
using Pingra.Application.Alerts;
using Pingra.Domain.Alerts;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// Raw SQL on purpose, for the same reasons as <see cref="LeaseStore"/>: EF has no SKIP LOCKED, and the outbox spans all
/// tenants. It returns ids and times only. A lease that ended without a completion means that a worker died during the attempt,
/// which counts as one.
/// </summary>
internal sealed class DeliveryLeaseStore(PingraDbContext db) : IDeliveryLeases, IDeliveryLock
{
    public async Task<IReadOnlyList<ClaimedDelivery>> ClaimAsync(
        string workerId, int limit, DateTimeOffset now, TimeSpan lease, CancellationToken ct) =>
        await db.Database.SqlQuery<ClaimedDelivery>(
            $"""
            WITH due AS (
                SELECT id FROM alert_deliveries
                WHERE status IN ('Pending', 'Failed') AND next_attempt_at <= {now} AND (lease_until IS NULL OR lease_until <= {now})
                ORDER BY next_attempt_at, id
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED
            )
            UPDATE alert_deliveries AS d
            SET lease_owner = {workerId}, lease_until = {now + lease},
                attempts = d.attempts + CASE WHEN d.lease_owner IS NULL THEN 0 ELSE 1 END,
                last_error = CASE WHEN d.lease_owner IS NULL THEN d.last_error ELSE {SendReasons.Interrupted} END
            FROM due
            WHERE d.id = due.id
            RETURNING d.id, d.organization_id, d.lease_until
            """).ToListAsync(ct);

    public async Task<bool> LockAsync(Guid deliveryId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM alert_deliveries WHERE id = {deliveryId} FOR UPDATE""").ToListAsync(ct)).Count == 1;

    public Task<int> ReleaseAllAsync(string workerId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"UPDATE alert_deliveries SET lease_owner = NULL, lease_until = NULL WHERE lease_owner = {workerId}", ct);
}

internal sealed class DeliveryStore(PingraDbContext db) : IDeliveries
{
    public Task<AlertDelivery?> ReadAsync(Guid id, CancellationToken ct) =>
        db.AlertDeliveries.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<AlertDelivery?> FindAsync(Guid id, CancellationToken ct) => db.AlertDeliveries.FirstOrDefaultAsync(d => d.Id == id, ct);
}
