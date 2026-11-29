using Pingra.Application.Common;

namespace Pingra.Application.Organizations;

public sealed class GetOrganization(IOrganizationQueries queries, ICurrentTenant tenant, ICurrentUser currentUser)
{
    public async Task<OrganizationDto> ExecuteAsync(CancellationToken ct) =>
        await queries.GetAsync(tenant.RequireId(), currentUser.RequireId(), ct) ?? throw OrganizationErrors.OrganizationNotFound();
}
