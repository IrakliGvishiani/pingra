using Pingra.Application.Common;

namespace Pingra.Application.Organizations;

public sealed class ListOwnOrganizations(IOrganizationQueries queries, ICurrentUser currentUser)
{
    public Task<PagedResult<OrganizationSummaryDto>> ExecuteAsync(PageRequest page, CancellationToken ct) =>
        queries.ListOwnAsync(currentUser.RequireId(), page, ct);
}
