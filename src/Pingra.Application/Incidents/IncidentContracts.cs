using Pingra.Application.Common;
using Pingra.Domain.Incidents;

namespace Pingra.Application.Incidents;

/// <summary>Subject to the tenant query filters.</summary>
public interface IIncidents
{
    void Add(Incident incident);

    Task<Incident?> FindOpenAsync(Guid monitorId, CancellationToken ct);
}

public interface IIncidentQueries
{
    /// <summary>The newest first.</summary>
    Task<PagedResult<IncidentListItemDto>> ListAsync(IncidentFilter filter, PageRequest page, CancellationToken ct);

    Task<IncidentDto?> FindAsync(Guid id, CancellationToken ct);
}
