using Pingra.Application.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Administration;

/// <summary>One row of the platform admin's list. Names and counts only, never content of the organization.</summary>
public sealed record PlatformOrganizationDto(
    Guid Id, string Name, string Slug, Guid PlanId, string PlanName, string? OwnerEmail, int MonitorCount, DateTimeOffset CreatedAt);

/// <summary>A plan with all its limits (docs/plans.md).</summary>
public sealed record PlanLimitsDto(
    Guid Id,
    string Name,
    int MaxMonitors,
    int MinIntervalSeconds,
    int RawRetentionDays,
    int MaxChannels,
    int MaxApiKeys,
    int MaxStatusPages,
    int ApiRequestsPerMinute,
    int RequestRunsPerMinute,
    int RequestRunsPerDay,
    int RequestHistorySize)
{
    public static PlanLimitsDto From(Plan plan) => new(
        plan.Id,
        plan.Name,
        plan.MaxMonitors,
        plan.MinIntervalSeconds,
        plan.RawRetentionDays,
        plan.MaxChannels,
        plan.MaxApiKeys,
        plan.MaxStatusPages,
        plan.ApiRequestsPerMinute,
        plan.RequestRunsPerMinute,
        plan.RequestRunsPerDay,
        plan.RequestHistorySize);
}

/// <summary>
/// Whether a user is a platform admin, read from the database on every request. The claim in the access token is only a hint for
/// the web app: it stays in a token for its whole lifetime, after the flag was taken back.
/// </summary>
public interface IPlatformAdmins
{
    Task<bool> IsPlatformAdminAsync(Guid userId, CancellationToken ct);
}

/// <summary>
/// The organizations of all tenants, for the platform admin. The only read of the API past the tenant filters and row level
/// security besides the key lookup and the public status page; an architecture test names every class that may use it.
/// </summary>
public interface IPlatformOrganizations
{
    /// <summary>Newest first.</summary>
    Task<PagedResult<PlatformOrganizationDto>> ListAsync(PageRequest page, CancellationToken ct);

    Task<PlatformOrganizationDto?> FindAsync(Guid organizationId, CancellationToken ct);
}

/// <summary>The plans. They belong to no tenant.</summary>
public interface IPlanCatalog
{
    Task<IReadOnlyList<Plan>> ListAsync(CancellationToken ct);
}
