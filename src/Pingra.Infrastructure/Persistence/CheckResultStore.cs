using Microsoft.EntityFrameworkCore;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Domain.Checks;

namespace Pingra.Infrastructure.Persistence;

internal sealed class CheckResultStore(PingraDbContext db) : ICheckResultQueries
{
    public Task<PagedResult<CheckResultDto>> ListAsync(
        Guid monitorId, DateTimeOffset? from, DateTimeOffset? to, PageRequest page, CancellationToken ct)
    {
        var query = db.CheckResults.AsNoTracking().Where(r => r.MonitorId == monitorId);
        if (from is not null)
        {
            query = query.Where(r => r.CheckedAt >= from);
        }

        if (to is not null)
        {
            query = query.Where(r => r.CheckedAt < to);
        }

        return query
            .OrderByDescending(r => r.CheckedAt).ThenByDescending(r => r.Id)
            .Select(r => new CheckResultDto(
                r.Id, r.CheckedAt, r.Success, r.StatusCode, r.ResponseMs, r.ErrorType == null ? null : r.ErrorType.ToString(), r.ErrorMessage))
            .ToPageAsync(page, ct);
    }

    public async Task<IReadOnlyList<CheckSample>> ReadSamplesAsync(Guid monitorId, DateTimeOffset from, int max, CancellationToken ct) =>
        await db.CheckResults.AsNoTracking()
            .Where(r => r.MonitorId == monitorId && r.CheckedAt >= from)
            .OrderByDescending(r => r.CheckedAt)
            .Take(max)
            .Select(r => new CheckSample(r.Success, r.ResponseMs, r.ErrorType))
            .ToListAsync(ct);
}
