using Pingra.Application.Common;

namespace Pingra.Application.Administration;

/// <summary>Every organization, for the platform admin. Only the endpoints behind the PlatformAdmin policy call this.</summary>
public sealed class ListPlatformOrganizations(IPlatformOrganizations organizations)
{
    public Task<PagedResult<PlatformOrganizationDto>> ExecuteAsync(PageRequest page, CancellationToken ct) => organizations.ListAsync(page, ct);
}
