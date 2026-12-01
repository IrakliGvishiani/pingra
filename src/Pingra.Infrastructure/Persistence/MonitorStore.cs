using Microsoft.EntityFrameworkCore;
using Pingra.Application.Common;
using Pingra.Application.Monitors;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Infrastructure.Persistence;

internal sealed class MonitorStore(PingraDbContext db) : IMonitors, IMonitorQueries, IPlans
{
    public void Add(Monitor monitor) => db.Monitors.Add(monitor);

    public void Remove(Monitor monitor) => db.Monitors.Remove(monitor);

    public Task<Monitor?> FindAsync(Guid id, CancellationToken ct) => db.Monitors.FirstOrDefaultAsync(m => m.Id == id, ct);

    public Task<int> CountAsync(CancellationToken ct) => db.Monitors.CountAsync(ct);

    public Task<Plan> GetAsync(Guid planId, CancellationToken ct) => db.Plans.AsNoTracking().SingleAsync(p => p.Id == planId, ct);

    public Task<PagedResult<MonitorListItemDto>> ListAsync(MonitorFilter filter, PageRequest page, CancellationToken ct)
    {
        IQueryable<Monitor> query = db.Monitors.AsNoTracking();
        if (filter.State is { } state)
        {
            query = query.Where(m => m.State == state);
        }

        if (filter.IsPaused is { } paused)
        {
            query = query.Where(m => m.IsPaused == paused);
        }

        if (filter.Search is { } search)
        {
            // The casts reach the text column behind the value objects.
            var pattern = $"%{EscapeLike(search)}%";
            query = query.Where(m =>
                EF.Functions.ILike((string)(object)m.Name, pattern, "\\") || EF.Functions.ILike((string)(object)m.Url, pattern, "\\"));
        }

        return query
            .OrderBy(m => m.Name).ThenBy(m => m.Id)
            .Select(m => new MonitorListItemDto(
                m.Id,
                m.Name.Value,
                m.Url.Value,
                m.Method.ToString(),
                m.State.ToString(),
                m.IsPaused,
                m.Interval.Seconds,
                m.LastCheckedAt,
                m.LastStatusCode,
                m.LastResponseMs,
                m.LastErrorType == null ? null : m.LastErrorType.ToString(),
                db.Incidents.Where(i => i.MonitorId == m.Id && i.Status == IncidentStatus.Open).Select(i => (Guid?)i.Id).FirstOrDefault(),
                m.ConfigErrorNotifiedAt != null))
            .ToPageAsync(page, ct);
    }

    public async Task<MonitorSummaryDto> SummarizeAsync(CancellationToken ct)
    {
        // Inside a tenant the filter leaves exactly one organization.
        var limit = await (from o in db.Organizations join p in db.Plans on o.PlanId equals p.Id select p.MaxMonitors).SingleAsync(ct);
        var groups = await db.Monitors
            .GroupBy(m => new { m.State, m.IsPaused })
            .Select(g => new { g.Key.State, g.Key.IsPaused, Count = g.Count() })
            .ToListAsync(ct);

        int Count(MonitorState state) => groups.Where(g => g.State == state).Sum(g => g.Count);
        return new MonitorSummaryDto(
            limit,
            groups.Sum(g => g.Count),
            groups.Where(g => g.IsPaused).Sum(g => g.Count),
            Count(MonitorState.Unknown),
            Count(MonitorState.Up),
            Count(MonitorState.Down),
            await db.Monitors.CountAsync(m => m.ConfigErrorNotifiedAt != null, ct));
    }

    private static string EscapeLike(string text) => text
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);
}
