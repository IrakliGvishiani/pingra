using Pingra.Application.Common;
using Pingra.Domain.Auditing;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed record PlanDto(
    string Name, int MaxMonitors, int MinIntervalSeconds, int RawRetentionDays, int MaxChannels, int MaxApiKeys, int MaxStatusPages);

/// <summary><see cref="Role"/> is the caller's own role.</summary>
public sealed record OrganizationDto(Guid Id, string Name, string Slug, string Role, PlanDto Plan, DateTimeOffset CreatedAt);

public sealed record OrganizationSummaryDto(Guid Id, string Name, string Slug, string Role, string PlanName, DateTimeOffset CreatedAt);

public sealed record MemberDto(Guid UserId, string Email, string DisplayName, string Role, DateTimeOffset JoinedAt);

/// <summary><see cref="Status"/>: Pending or Expired (accepted and revoked invitations are not listed).</summary>
public sealed record InvitationDto(
    Guid Id, string Email, string Role, string Status, Guid InvitedBy, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>
/// Persistence of organizations. Every method is subject to the tenant query filters: inside a tenant it sees
/// that tenant only, outside it sees the caller's own memberships and invitations only.
/// </summary>
public interface IOrganizationStore
{
    void Add(Organization organization);

    void Remove(Organization organization);

    void Add(OrganizationInvitation invitation);

    void Add(AuditLogEntry entry);

    Task<OrganizationRole?> FindOwnRoleAsync(Guid organizationId, Guid userId, CancellationToken ct);

    /// <summary>Locks the organization row for the transaction, then loads it with its members.</summary>
    Task<Organization?> LoadForUpdateAsync(Guid organizationId, CancellationToken ct);

    Task<OrganizationInvitation?> FindInvitationAsync(Guid id, CancellationToken ct);

    Task<OrganizationInvitation?> FindInvitationByHashAsync(string tokenHash, CancellationToken ct);

    /// <summary>The organization of an invitation, without tracking it.</summary>
    Task<Guid?> FindInvitationOrganizationAsync(string tokenHash, CancellationToken ct);

    Task<OrganizationInvitation?> FindOpenInvitationAsync(string normalizedEmail, CancellationToken ct);

    Task<bool> IsMemberEmailAsync(string normalizedEmail, CancellationToken ct);

    Task SaveAsync(CancellationToken ct);

    Task<OrganizationDto?> GetAsync(Guid organizationId, Guid userId, CancellationToken ct);

    Task<PagedResult<OrganizationSummaryDto>> ListOwnAsync(Guid userId, PageRequest page, CancellationToken ct);

    Task<PagedResult<MemberDto>> ListMembersAsync(PageRequest page, CancellationToken ct);

    Task<MemberDto?> GetMemberAsync(Guid userId, CancellationToken ct);

    Task<PagedResult<InvitationDto>> ListInvitationsAsync(PageRequest page, DateTimeOffset now, CancellationToken ct);
}
