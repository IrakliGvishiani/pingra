using Microsoft.EntityFrameworkCore;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Auditing;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence;

/// <summary>No query here names the tenant: the global query filters of the DbContext do that.</summary>
internal sealed class OrganizationStore(PingraDbContext db) : IOrganizationStore
{
    public void Add(Organization organization) => db.Organizations.Add(organization);

    public void Remove(Organization organization) => db.Organizations.Remove(organization);

    public void Add(OrganizationInvitation invitation) => db.OrganizationInvitations.Add(invitation);

    public void Add(AuditLogEntry entry) => db.AuditLog.Add(entry);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public Task<OrganizationRole?> FindOwnRoleAsync(Guid organizationId, Guid userId, CancellationToken ct) =>
        db.OrganizationMembers
            .Where(m => m.OrganizationId == organizationId && m.UserId == userId)
            .Select(m => (OrganizationRole?)m.Role)
            .FirstOrDefaultAsync(ct);

    public async Task<Organization?> LoadForUpdateAsync(Guid organizationId, CancellationToken ct)
    {
        await db.LockOrganizationAsync(organizationId, ct);
        return await db.Organizations.Include(o => o.Members).FirstOrDefaultAsync(o => o.Id == organizationId, ct);
    }

    public Task<OrganizationInvitation?> FindInvitationAsync(Guid id, CancellationToken ct) =>
        db.OrganizationInvitations.FirstOrDefaultAsync(i => i.Id == id, ct);

    public Task<OrganizationInvitation?> FindInvitationByHashAsync(string tokenHash, CancellationToken ct) =>
        db.OrganizationInvitations.FirstOrDefaultAsync(i => i.TokenHash == tokenHash, ct);

    public Task<Guid?> FindInvitationOrganizationAsync(string tokenHash, CancellationToken ct) =>
        db.OrganizationInvitations
            .Where(i => i.TokenHash == tokenHash)
            .Select(i => (Guid?)i.OrganizationId)
            .FirstOrDefaultAsync(ct);

    public Task<OrganizationInvitation?> FindOpenInvitationAsync(string normalizedEmail, CancellationToken ct) =>
        db.OrganizationInvitations.FirstOrDefaultAsync(
            i => i.NormalizedEmail == normalizedEmail && i.AcceptedAt == null && i.RevokedAt == null, ct);

    public Task<bool> IsMemberEmailAsync(string normalizedEmail, CancellationToken ct) =>
        db.OrganizationMembers.AnyAsync(
            m => db.Users.Any(u => u.Id == m.UserId && u.NormalizedEmail == normalizedEmail), ct);

    public Task<OrganizationDto?> GetAsync(Guid organizationId, Guid userId, CancellationToken ct) =>
        (from o in db.Organizations
         join p in db.Plans on o.PlanId equals p.Id
         join m in db.OrganizationMembers on o.Id equals m.OrganizationId
         where o.Id == organizationId && m.UserId == userId
         select new OrganizationDto(
             o.Id,
             o.Name,
             o.Slug.Value,
             m.Role.ToString(),
             new PlanDto(p.Name, p.MaxMonitors, p.MinIntervalSeconds, p.RawRetentionDays, p.MaxChannels, p.MaxApiKeys, p.MaxStatusPages),
             o.CreatedAt)).FirstOrDefaultAsync(ct);

    public async Task<PagedResult<OrganizationSummaryDto>> ListOwnAsync(Guid userId, PageRequest page, CancellationToken ct)
    {
        var query =
            from m in db.OrganizationMembers
            join o in db.Organizations on m.OrganizationId equals o.Id
            join p in db.Plans on o.PlanId equals p.Id
            where m.UserId == userId
            orderby o.Name, o.Id
            select new OrganizationSummaryDto(o.Id, o.Name, o.Slug.Value, m.Role.ToString(), p.Name, o.CreatedAt);
        return await PageAsync(query, page, ct);
    }

    public Task<PagedResult<MemberDto>> ListMembersAsync(PageRequest page, CancellationToken ct) =>
        PageAsync(
            from m in db.OrganizationMembers
            join u in db.Users on m.UserId equals u.Id
            orderby m.JoinedAt, m.UserId
            select new MemberDto(m.UserId, u.Email!, u.DisplayName, m.Role.ToString(), m.JoinedAt),
            page,
            ct);

    public Task<MemberDto?> GetMemberAsync(Guid userId, CancellationToken ct) =>
        (from m in db.OrganizationMembers
         join u in db.Users on m.UserId equals u.Id
         where m.UserId == userId
         select new MemberDto(m.UserId, u.Email!, u.DisplayName, m.Role.ToString(), m.JoinedAt)).FirstOrDefaultAsync(ct);

    public Task<PagedResult<InvitationDto>> ListInvitationsAsync(PageRequest page, DateTimeOffset now, CancellationToken ct) =>
        PageAsync(
            from i in db.OrganizationInvitations
            where i.AcceptedAt == null && i.RevokedAt == null
            orderby i.CreatedAt descending, i.Id
            select new InvitationDto(
                i.Id, i.Email.Value, i.Role.ToString(), i.ExpiresAt <= now ? "Expired" : "Pending", i.InvitedBy, i.CreatedAt, i.ExpiresAt),
            page,
            ct);

    private static async Task<PagedResult<T>> PageAsync<T>(IQueryable<T> query, PageRequest page, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var items = await query.Skip(page.Skip).Take(page.PageSize).ToListAsync(ct);
        return new PagedResult<T>(items, page.Page, page.PageSize, total);
    }
}
