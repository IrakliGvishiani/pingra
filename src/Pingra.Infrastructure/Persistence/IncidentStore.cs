using Microsoft.EntityFrameworkCore;
using Pingra.Application.Common;
using Pingra.Application.Incidents;
using Pingra.Domain.Alerts;
using Pingra.Domain.Incidents;

namespace Pingra.Infrastructure.Persistence;

internal sealed class IncidentStore(PingraDbContext db) : IIncidents, IIncidentQueries
{
    public void Add(Incident incident) => db.Incidents.Add(incident);

    public Task<Incident?> FindOpenAsync(Guid monitorId, CancellationToken ct) =>
        db.Incidents.FirstOrDefaultAsync(i => i.MonitorId == monitorId && i.Status == IncidentStatus.Open, ct);

    public Task<PagedResult<IncidentListItemDto>> ListAsync(IncidentFilter filter, PageRequest page, CancellationToken ct)
    {
        IQueryable<Incident> query = db.Incidents.AsNoTracking();
        if (filter.Status is { } status)
        {
            query = query.Where(i => i.Status == status);
        }

        if (filter.MonitorId is { } monitorId)
        {
            query = query.Where(i => i.MonitorId == monitorId);
        }

        return Items(query.OrderByDescending(i => i.StartedAt).ThenByDescending(i => i.Id)).ToPageAsync(page, ct);
    }

    public async Task<IncidentDto?> FindAsync(Guid id, CancellationToken ct)
    {
        if (await Items(db.Incidents.AsNoTracking().Where(i => i.Id == id)).FirstOrDefaultAsync(ct) is not { } incident)
        {
            return null;
        }

        var deliveries = await (
            from d in db.AlertDeliveries.AsNoTracking()
            where d.IncidentId == id
            join c in db.AlertChannels on d.ChannelId equals c.Id into channels
            from c in channels.DefaultIfEmpty()
            orderby d.CreatedAt, d.Id
            select new DeliveryDto(
                d.Id,
                d.ChannelId,
                c == null ? null : c.Name,
                c == null ? null : c.Type.ToString(),
                d.Event.ToString(),
                d.Status.ToString(),
                d.Attempts,
                d.CreatedAt,
                d.Status == DeliveryStatus.Pending || d.Status == DeliveryStatus.Failed ? d.NextAttemptAt : null,
                d.SentAt,
                d.LastError)).ToListAsync(ct);
        return new IncidentDto(incident, deliveries);
    }

    private IQueryable<IncidentListItemDto> Items(IQueryable<Incident> incidents) =>
        from i in incidents
        join m in db.Monitors on i.MonitorId equals m.Id
        select new IncidentListItemDto(
            i.Id,
            i.MonitorId,
            m.Name.Value,
            i.Status.ToString(),
            i.StartedAt,
            i.ResolvedAt,
            i.ResolvedReason == null ? null : i.ResolvedReason.ToString(),
            i.Cause.ToString(),
            i.LastStatusCode,
            i.FailedChecks);
}
