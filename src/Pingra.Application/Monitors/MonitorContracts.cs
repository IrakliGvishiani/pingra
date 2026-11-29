using Pingra.Application.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

// Subject to the tenant query filters, like the interfaces of the organizations.

public interface IMonitors
{
    void Add(Monitor monitor);

    void Remove(Monitor monitor);

    Task<Monitor?> FindAsync(Guid id, CancellationToken ct);

    Task<int> CountAsync(CancellationToken ct);
}

public interface IMonitorQueries
{
    Task<PagedResult<MonitorListItemDto>> ListAsync(MonitorFilter filter, PageRequest page, CancellationToken ct);

    Task<MonitorSummaryDto> SummarizeAsync(CancellationToken ct);
}

public interface IPlans
{
    Task<Plan> GetAsync(Guid planId, CancellationToken ct);
}
