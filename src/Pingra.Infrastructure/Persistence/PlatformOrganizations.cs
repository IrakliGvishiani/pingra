using Microsoft.EntityFrameworkCore;
using Pingra.Application.Administration;
using Pingra.Application.Common;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence.RowSecurity;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// The list of the platform admin across all tenants (docs/plans.md). The way past row level security is opened once, around one
/// query that skips the tenant filters of three tables: organizations, their members (for the first owner's email) and monitors
/// (counted only). Nothing else of a tenant is read. An architecture test pins this and names the only classes that may use it.
/// </summary>
internal sealed class PlatformOrganizations(PingraDbContext db, SystemAccess system) : IPlatformOrganizations
{
    public async Task<PagedResult<PlatformOrganizationDto>> ListAsync(PageRequest page, CancellationToken ct)
    {
        var rows = await ReadAsync(rows => rows.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id).ToPageAsync(page, ct));
        return new PagedResult<PlatformOrganizationDto>([.. rows.Items.Select(r => r.ToDto())], rows.Page, rows.PageSize, rows.TotalCount);
    }

    public async Task<PlatformOrganizationDto?> FindAsync(Guid organizationId, CancellationToken ct) =>
        (await ReadAsync(rows => rows.SingleOrDefaultAsync(o => o.Id == organizationId, ct)))?.ToDto();

    private async Task<T> ReadAsync<T>(Func<IQueryable<Row>, Task<T>> read)
    {
        using (system.Open())
        {
            return await read(
                from o in db.Organizations.IgnoreQueryFilters()
                join p in db.Plans on o.PlanId equals p.Id
                select new Row
                {
                    Id = o.Id,
                    Name = o.Name,
                    Slug = o.Slug.Value,
                    PlanId = p.Id,
                    PlanName = p.Name,
                    OwnerEmail = (from m in db.OrganizationMembers.IgnoreQueryFilters()
                                  join u in db.Users on m.UserId equals u.Id
                                  where m.OrganizationId == o.Id && m.Role == OrganizationRole.Owner
                                  orderby m.JoinedAt, m.UserId
                                  select u.Email).FirstOrDefault(),
                    MonitorCount = db.Monitors.IgnoreQueryFilters().Count(m => m.OrganizationId == o.Id),
                    CreatedAt = o.CreatedAt,
                });
        }
    }

    /// <summary>Member-initialized, so that EF can sort by its properties; turned into the DTO after it was read.</summary>
    private sealed class Row
    {
        public Guid Id { get; init; }

        public string Name { get; init; } = string.Empty;

        public string Slug { get; init; } = string.Empty;

        public Guid PlanId { get; init; }

        public string PlanName { get; init; } = string.Empty;

        public string? OwnerEmail { get; init; }

        public int MonitorCount { get; init; }

        public DateTimeOffset CreatedAt { get; init; }

        public PlatformOrganizationDto ToDto() => new(Id, Name, Slug, PlanId, PlanName, OwnerEmail, MonitorCount, CreatedAt);
    }
}

/// <summary>Plans belong to no tenant.</summary>
internal sealed class PlanCatalog(PingraDbContext db) : IPlanCatalog
{
    public async Task<IReadOnlyList<Plan>> ListAsync(CancellationToken ct) =>
        await db.Plans.AsNoTracking().OrderBy(p => p.MaxMonitors).ThenBy(p => p.Name).ToListAsync(ct);
}
