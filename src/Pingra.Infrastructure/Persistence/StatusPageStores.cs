using Microsoft.EntityFrameworkCore;
using Pingra.Application.StatusPages;
using Pingra.Domain.StatusPages;

namespace Pingra.Infrastructure.Persistence;

internal sealed class StatusPageStore(PingraDbContext db) : IStatusPages
{
    public void Add(StatusPage page) => db.StatusPages.Add(page);

    public void Remove(StatusPage page) => db.StatusPages.Remove(page);

    public Task<StatusPage?> FindAsync(Guid id, CancellationToken ct) =>
        db.StatusPages.Include(p => p.Monitors).SingleOrDefaultAsync(p => p.Id == id, ct);

    public Task<int> CountAsync(CancellationToken ct) => db.StatusPages.CountAsync(ct);

    public async Task<IReadOnlyList<StatusPage>> ListAsync(CancellationToken ct) =>
        await db.StatusPages.AsNoTracking().Include(p => p.Monitors).OrderBy(p => p.CreatedAt).ToListAsync(ct);
}

internal sealed class MonitorNameStore(PingraDbContext db) : IMonitorNames
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindAsync(IReadOnlyCollection<Guid> monitorIds, CancellationToken ct) =>
        (await db.Monitors.AsNoTracking().Where(m => monitorIds.Contains(m.Id)).Select(m => new { m.Id, m.Name }).ToListAsync(ct))
            .ToDictionary(m => m.Id, m => m.Name.Value);
}
