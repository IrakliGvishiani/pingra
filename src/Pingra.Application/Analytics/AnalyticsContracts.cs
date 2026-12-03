using Pingra.Domain.Analytics;

namespace Pingra.Application.Analytics;

/// <summary>An organization, as the jobs of the Worker see it before they enter it.</summary>
public sealed record OrganizationRef(Guid Id, int RawRetentionDays);

/// <summary>
/// Ids and times across all tenants, so that a job knows which tenants to enter. Never content: everything else is read
/// inside the tenant.
/// </summary>
public interface ITenantDirectory
{
    Task<IReadOnlyList<OrganizationRef>> ListOrganizationsAsync(CancellationToken ct);

    /// <summary>Null when there are no results at all.</summary>
    Task<DateTimeOffset?> FindEarliestResultAsync(CancellationToken ct);

    /// <summary>Unconfirmed accounts created before the time, with the organizations they belong to.</summary>
    Task<IReadOnlyList<UnconfirmedAccount>> FindUnconfirmedAccountsAsync(DateTimeOffset createdBefore, int limit, CancellationToken ct);
}

public sealed record UnconfirmedAccount(Guid UserId, IReadOnlyList<Guid> OrganizationIds);

/// <summary>Jobs that only one worker may run at a time, and how far they got.</summary>
public interface IJobLeases
{
    /// <summary>True when this worker holds the job now, also when it held it already.</summary>
    Task<bool> TryAcquireAsync(string job, string owner, DateTimeOffset now, TimeSpan lease, CancellationToken ct);

    Task ReleaseAsync(string job, string owner, CancellationToken ct);

    Task<DateTimeOffset?> ReadWatermarkAsync(string job, CancellationToken ct);

    /// <summary>Only forward, and only while the lease is held. False when it is not held any more.</summary>
    Task<bool> AdvanceWatermarkAsync(string job, string owner, DateTimeOffset watermark, DateTimeOffset now, CancellationToken ct);
}

public static class JobNames
{
    public const string Rollups = "rollups";
    public const string Retention = "retention";
}

// Subject to the tenant query filters.

public interface IRollupSource
{
    /// <summary>The raw results of [from, to).</summary>
    Task<IReadOnlyList<RollupSample>> ReadAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

public interface IRollups
{
    /// <summary>To change them: [from, to).</summary>
    Task<IReadOnlyList<CheckRollup>> FindAsync(RollupGranularity granularity, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    void Add(CheckRollup rollup);
}
