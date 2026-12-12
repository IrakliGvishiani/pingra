using Pingra.Application.Common;

namespace Pingra.Application.Requests;

/// <summary>The history of the organization, the newest first. Members and above.</summary>
public sealed class ListRequestRuns(ICurrentTenant tenant, ICurrentApiKey apiKey, IRequestRuns runs)
{
    public Task<PagedResult<RequestRunListItemDto>> ExecuteAsync(PageRequest page, CancellationToken ct)
    {
        RunnerAccess.Ensure(tenant, apiKey);
        return runs.ListAsync(page, ct);
    }
}
