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
