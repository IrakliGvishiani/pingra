using Microsoft.EntityFrameworkCore;
using Pingra.Application.Incidents;
using Pingra.Domain.Incidents;

namespace Pingra.Infrastructure.Persistence;

internal sealed class IncidentStore(PingraDbContext db) : IIncidents
{
    public void Add(Incident incident) => db.Incidents.Add(incident);

    public Task<Incident?> FindOpenAsync(Guid monitorId, CancellationToken ct) =>
        db.Incidents.FirstOrDefaultAsync(i => i.MonitorId == monitorId && i.Status == IncidentStatus.Open, ct);
}
