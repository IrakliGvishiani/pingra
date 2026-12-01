using Pingra.Domain.Incidents;

namespace Pingra.Application.Incidents;

/// <summary>Subject to the tenant query filters.</summary>
public interface IIncidents
{
    void Add(Incident incident);

    Task<Incident?> FindOpenAsync(Guid monitorId, CancellationToken ct);
}
