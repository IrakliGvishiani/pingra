using Pingra.Application.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

// Persistence of organizations, one interface per role. Every method is subject to the tenant query filters: inside a
// tenant it sees that tenant only, outside it sees the caller's own memberships and invitations only.

public interface IOrganizations
{
    void Add(Organization organization);

    void Remove(Organization organization);

    /// <summary>Locks the organization row for the transaction, then loads it with its members.</summary>
    Task<Organization?> LoadForUpdateAsync(Guid organizationId, CancellationToken ct);
}

public interface IOrganizationQueries
{
    Task<OrganizationDto?> GetAsync(Guid organizationId, Guid userId, CancellationToken ct);

    Task<PagedResult<OrganizationSummaryDto>> ListOwnAsync(Guid userId, PageRequest page, CancellationToken ct);
}

/// <summary>Decides whether someone belongs to an organization, before a tenant is entered.</summary>
public interface IMembershipResolver
{
    Task<OrganizationRole?> FindOwnRoleAsync(Guid organizationId, Guid userId, CancellationToken ct);
}

public interface IMemberQueries
{
    Task<PagedResult<MemberDto>> ListAsync(PageRequest page, CancellationToken ct);

    Task<MemberDto?> GetAsync(Guid userId, CancellationToken ct);

    Task<bool> HasEmailAsync(string normalizedEmail, CancellationToken ct);
}

public interface IInvitations
{
    void Add(OrganizationInvitation invitation);

    Task<OrganizationInvitation?> FindAsync(Guid id, CancellationToken ct);

    Task<OrganizationInvitation?> FindByHashAsync(string tokenHash, CancellationToken ct);

    Task<OrganizationInvitation?> FindOpenAsync(string normalizedEmail, CancellationToken ct);

    /// <summary>The organization of an invitation, without tracking it.</summary>
    Task<Guid?> FindOrganizationAsync(string tokenHash, CancellationToken ct);
}

public interface IInvitationQueries
{
    Task<PagedResult<InvitationDto>> ListAsync(PageRequest page, DateTimeOffset now, CancellationToken ct);
}
