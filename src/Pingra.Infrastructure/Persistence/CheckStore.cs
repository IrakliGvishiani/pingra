using Microsoft.EntityFrameworkCore;
using Pingra.Application.Checks;
using Pingra.Domain.Checks;

namespace Pingra.Infrastructure.Persistence;

internal sealed class CheckStore(PingraDbContext db) : ICheckStore
{
    public Task<Monitor?> ReadAsync(Guid monitorId, CancellationToken ct) =>
        db.Monitors.AsNoTracking().FirstOrDefaultAsync(m => m.Id == monitorId, ct);

    public Task<Monitor?> FindAsync(Guid monitorId, CancellationToken ct) =>
        db.Monitors.FirstOrDefaultAsync(m => m.Id == monitorId, ct);

    public void Add(CheckResult result) => db.CheckResults.Add(result);
}
