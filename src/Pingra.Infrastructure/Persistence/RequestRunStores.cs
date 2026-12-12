using Microsoft.EntityFrameworkCore;
using Pingra.Application.Common;
using Pingra.Application.Requests;
using Pingra.Domain.Organizations;
using Pingra.Domain.Requests;

namespace Pingra.Infrastructure.Persistence;

/// <summary>The history, through the tenant query filters and row level security.</summary>
internal sealed class RequestRunStore(PingraDbContext db) : IRequestRuns
{
    public void Add(RequestRun run) => db.RequestRuns.Add(run);

    public void Remove(RequestRun run) => db.RequestRuns.Remove(run);

    public Task<RequestRun?> FindAsync(Guid id, CancellationToken ct) => db.RequestRuns.FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<PagedResult<RequestRunListItemDto>> ListAsync(PageRequest page, CancellationToken ct)
    {
        var total = await db.RequestRuns.CountAsync(ct);
        var rows = await Newest()
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Select(r => new { r.Id, r.Method, r.Url, r.StatusCode, r.ErrorCode, r.DurationMs, r.RanAt, r.UserId })
            .ToListAsync(ct);
        return new PagedResult<RequestRunListItemDto>(
            [.. rows.Select(r => new RequestRunListItemDto(r.Id, r.Method.ToString(), r.Url, r.StatusCode, r.ErrorCode, r.DurationMs, r.RanAt, r.UserId))],
            page.Page,
            page.PageSize,
            total);
    }

    public Task TrimAsync(int keep, CancellationToken ct) =>
        db.RequestRuns.Where(r => Newest().Skip(keep).Select(o => o.Id).Contains(r.Id)).ExecuteDeleteAsync(ct);

    public Task<int> RemoveAllAsync(CancellationToken ct) => db.RequestRuns.ExecuteDeleteAsync(ct);

    private IQueryable<RequestRun> Newest() => db.RequestRuns.OrderByDescending(r => r.RanAt).ThenByDescending(r => r.Id);
}

/// <summary>The plan of the organization of this scope, read on every call: a plan change applies to the next run.</summary>
internal sealed class CurrentPlan(PingraDbContext db, ICurrentTenant tenant) : ICurrentPlan
{
    public Task<Plan> GetAsync(CancellationToken ct)
    {
        var organizationId = tenant.OrganizationId ?? throw new InvalidOperationException("No tenant selected.");
        return db.Organizations.AsNoTracking()
            .Where(o => o.Id == organizationId)
            .Join(db.Plans.AsNoTracking(), o => o.PlanId, p => p.Id, (o, p) => p)
            .SingleAsync(ct);
    }
}
