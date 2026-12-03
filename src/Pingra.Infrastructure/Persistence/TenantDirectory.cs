using Microsoft.EntityFrameworkCore;
using Pingra.Application.Analytics;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// The only reads past the tenant filters for the jobs of the Worker. It returns ids and times, never content: the jobs
/// enter each tenant and do the rest through the filters.
/// </summary>
internal sealed class TenantDirectory(PingraDbContext db) : ITenantDirectory
{
    public async Task<IReadOnlyList<OrganizationRef>> ListOrganizationsAsync(CancellationToken ct) =>
        await (from o in db.Organizations.IgnoreQueryFilters()
               join p in db.Plans on o.PlanId equals p.Id
               orderby o.Id
               select new OrganizationRef(o.Id, p.RawRetentionDays)).ToListAsync(ct);

    public async Task<DateTimeOffset?> FindEarliestResultAsync(CancellationToken ct) =>
        await db.CheckResults.IgnoreQueryFilters().MinAsync(r => (DateTimeOffset?)r.CheckedAt, ct);

    public async Task<IReadOnlyList<UnconfirmedAccount>> FindUnconfirmedAccountsAsync(DateTimeOffset createdBefore, int limit, CancellationToken ct)
    {
        var users = await db.Users
            .Where(u => !u.EmailConfirmed && u.CreatedAt < createdBefore)
            .OrderBy(u => u.CreatedAt)
            .Select(u => u.Id)
            .Take(limit)
            .ToListAsync(ct);
        var memberships = await db.OrganizationMembers.IgnoreQueryFilters()
            .Where(m => users.Contains(m.UserId))
            .Select(m => new { m.UserId, m.OrganizationId })
            .ToListAsync(ct);
        return [.. users.Select(u => new UnconfirmedAccount(u, [.. memberships.Where(m => m.UserId == u).Select(m => m.OrganizationId)]))];
    }
}

/// <summary>Deletes accounts that were never confirmed. Looks past the filters only to see whether a user still belongs anywhere.</summary>
internal sealed class AccountPurgeStore(PingraDbContext db) : IAccountPurge
{
    /// <summary>Runs in the tenant of the organization. One statement, so that nothing can be added in between.</summary>
    public async Task<bool> DeleteEmptyOrganizationAsync(Guid userId, CancellationToken ct) =>
        await db.Organizations
            .Where(o => o.Members.Count == 1 && o.Members.Any(m => m.UserId == userId)
                && !db.Monitors.Any() && !db.AlertChannels.Any() && !db.OrganizationInvitations.Any())
            .ExecuteDeleteAsync(ct) == 1;

    public async Task<bool> DeleteUnconfirmedUserAsync(Guid userId, DateTimeOffset createdBefore, CancellationToken ct) =>
        await db.Users
            .Where(u => u.Id == userId && !u.EmailConfirmed && u.CreatedAt < createdBefore)
            .Where(u => !db.OrganizationMembers.IgnoreQueryFilters().Any(m => m.UserId == u.Id))
            .ExecuteDeleteAsync(ct) == 1;
}
