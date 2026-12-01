using Pingra.Domain.Checks;

namespace Pingra.Application.Checks;

/// <summary>A monitor this worker may check now, and the tenant to enter for it.</summary>
public sealed record ClaimedMonitor(Guid Id, Guid OrganizationId, DateTimeOffset NextRunAt);

/// <summary>
/// The schedule of all organizations. Works across tenants, so it returns ids only and never content.
/// </summary>
public interface IMonitorLeases
{
    /// <summary>
    /// Takes due monitors that nobody else holds, the oldest first. Atomic: two workers never get the same one. A lease
    /// ends on its own after the timeout of the monitor and a margin.
    /// </summary>
    Task<IReadOnlyList<ClaimedMonitor>> ClaimAsync(string workerId, int limit, DateTimeOffset now, CancellationToken ct);

    /// <summary>Gives everything back that this worker still holds, so that others do not have to wait for the lease to end.</summary>
    Task<int> ReleaseAllAsync(string workerId, CancellationToken ct);
}

/// <summary>Completions and everything else that decides about the state of a monitor run one after the other.</summary>
public interface IMonitorLock
{
    /// <summary>Locks the row for the transaction. False when the monitor does not exist (any more).</summary>
    Task<bool> LockAsync(Guid monitorId, CancellationToken ct);
}

/// <summary>Subject to the tenant query filters.</summary>
public interface ICheckStore
{
    /// <summary>A snapshot for the duration of a check. Null when the monitor does not exist (any more).</summary>
    Task<Monitor?> ReadAsync(Guid monitorId, CancellationToken ct);

    /// <summary>To change it. Null when the monitor does not exist (any more).</summary>
    Task<Monitor?> FindAsync(Guid monitorId, CancellationToken ct);

    void Add(CheckResult result);
}
