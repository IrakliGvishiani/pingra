using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Pingra.Application.Common;
using Pingra.Application.StatusPages;
using Pingra.Domain.Analytics;
using Pingra.Domain.Incidents;
using Pingra.Domain.StatusPages;

namespace Pingra.Infrastructure.Persistence;

/// <summary>
/// The read model of public status pages (ADR 0017). The tenant filters are skipped exactly once: to find a published page
/// by its slug, in status_pages only, returning no content. Everything else is read after entering the organization of
/// that page, so the filters keep every row of other organizations out. Only public fields leave this class.
/// </summary>
internal sealed class PublicStatusReader(PingraDbContext db, ICurrentTenant tenant, TimeProvider timeProvider) : IPublicStatusReader
{
    public const int Days = 90;
    public const int MaxIncidents = 50;

    public async Task<PublishedPage?> FindPublishedAsync(string slug, CancellationToken ct)
    {
        var key = StatusPageSlug.FromStorage(slug);
        return await db.StatusPages.IgnoreQueryFilters().AsNoTracking().Where(p => p.IsPublished && p.Slug == key)
            .Select(p => new PublishedPage(p.Id, p.OrganizationId, p.Version))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<PublicStatusPageDto> ReadAsync(PublishedPage published, CancellationToken ct)
    {
        tenant.EnterAsSystem(published.OrganizationId);
        var now = timeProvider.GetUtcNow();
        var page = await db.StatusPages.AsNoTracking().SingleAsync(p => p.Id == published.Id, ct);

        // A join with monitors: the filter drops any row that points at a monitor of another organization.
        var shown = await db.StatusPageMonitors.AsNoTracking()
            .Where(s => s.StatusPageId == published.Id)
            .Join(db.Monitors, s => s.MonitorId, m => m.Id, (s, m) => new { s.MonitorId, s.DisplayName, s.Position, m.IsPaused, m.LastCheckedAt })
            .OrderBy(s => s.Position)
            .ToListAsync(ct);
        var ids = shown.Select(s => s.MonitorId).ToList();
        var names = shown.ToDictionary(s => s.MonitorId, s => s.DisplayName);

        var open = await db.Incidents.AsNoTracking()
            .Where(i => ids.Contains(i.MonitorId) && i.Status == IncidentStatus.Open)
            .Select(i => new { i.MonitorId, i.Cause })
            .ToListAsync(ct);

        var today = RollupSchedule.DayOf(now);
        var first = today.AddDays(-(Days - 1));
        var rollups = await db.CheckRollups.AsNoTracking()
            .Where(r => ids.Contains(r.MonitorId) && r.Granularity == RollupGranularity.Day && r.BucketStart >= first)
            .Select(r => new { r.MonitorId, r.BucketStart, r.Counted, r.Successes })
            .ToListAsync(ct);

        var since = now.AddDays(-Days);
        var incidents = await db.Incidents.AsNoTracking()
            .Where(i => ids.Contains(i.MonitorId) && (i.ResolvedAt == null || i.ResolvedAt >= since))
            .OrderByDescending(i => i.StartedAt)
            .Take(MaxIncidents)
            .Select(i => new { i.MonitorId, i.StartedAt, i.ResolvedAt })
            .ToListAsync(ct);

        var monitors = shown.Select(s =>
        {
            var cause = open.FirstOrDefault(o => o.MonitorId == s.MonitorId)?.Cause;
            var own = rollups.Where(r => r.MonitorId == s.MonitorId).ToLookup(r => r.BucketStart);
            var days = Enumerable.Range(0, Days).Select(d =>
            {
                var day = first.AddDays(d);
                var (counted, successes) = (own[day].Sum(r => r.Counted), own[day].Sum(r => r.Successes));
                return new PublicDayDto(DateOnly.FromDateTime(day.UtcDateTime), counted, counted - successes, Uptime.Percent(successes, counted));
            }).ToList();
            var state = PublicStatus.Of(cause, s.IsPaused, s.LastCheckedAt is not null);
            return (State: state, Dto: new PublicMonitorDto(
                s.DisplayName, Name(state), Uptime.Percent(days.Sum(d => d.Checks - d.Failures), days.Sum(d => d.Checks)), days));
        }).ToList();

        return new PublicStatusPageDto(
            page.Title,
            page.Description,
            page.NoIndex,
            Name(PublicStatus.Worst(monitors.Select(m => m.State))),
            now,
            [.. monitors.Select(m => m.Dto)],
            [.. incidents.Select(i => new PublicIncidentDto(
                names[i.MonitorId],
                i.StartedAt,
                i.ResolvedAt,
                (long)((i.ResolvedAt ?? now) - i.StartedAt).TotalSeconds,
                i.ResolvedAt is null))]);
    }

    private static string Name(PublicState state) => state.ToString().ToLowerInvariant();
}

/// <summary>Read models for a short time (ADR 0016). The key contains the version, so a change of the page is a miss.</summary>
internal sealed class PublicStatusCache(IMemoryCache cache, Microsoft.Extensions.Options.IOptions<PublicStatusOptions> options)
    : IPublicStatusCache
{
    public async Task<PublicStatusPageDto> GetOrAddAsync(PublishedPage page, Func<Task<PublicStatusPageDto>> read)
    {
        var key = $"public-status:{page.Id}:{page.Version}";
        if (cache.TryGetValue(key, out PublicStatusPageDto? cached) && cached is not null)
        {
            return cached;
        }

        var model = await read();
        cache.Set(key, model, TimeSpan.FromSeconds(options.Value.CacheSeconds));
        return model;
    }
}

public sealed class PublicStatusOptions
{
    public const string Section = "PublicStatus";

    /// <summary>How long the server keeps a read model, and how long browsers may keep it.</summary>
    public int CacheSeconds { get; set; } = 30;

    /// <summary>Requests to the public endpoint for each client address and minute.</summary>
    public int RequestsPerMinute { get; set; } = 120;
}
