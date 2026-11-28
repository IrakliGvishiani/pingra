using Microsoft.EntityFrameworkCore;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// The only raw SQL on product tables. It returns no data, it only takes row locks inside a transaction, so it
/// cannot leak anything past the tenant query filters.
/// </summary>
internal static class RowLocks
{
    public static async Task<bool> LockUserAsync(this PingraDbContext db, Guid userId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM users WHERE id = {userId} FOR UPDATE""").ToListAsync(ct)).Count == 1;

    public static async Task<bool> LockOrganizationAsync(this PingraDbContext db, Guid organizationId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM organizations WHERE id = {organizationId} FOR UPDATE""").ToListAsync(ct)).Count == 1;
}
