namespace Pingra.Application.Analytics;

/// <summary>What a retention run may delete. Rows older than a time; null means: nothing of this kind.</summary>
public enum RetentionTarget
{
    RawResults,
    HourlyRollups,
    DailyRollups,
    TerminalDeliveries,
    TestDeliveries,
    ResolvedIncidents,
    RefreshTokens,
    OneTimeTokens,
    RequestRuns,
}

public sealed record RetentionLimits(int BatchSize, TimeSpan PauseBetweenBatches, int MaxBatchesPerTarget, bool DryRun);

/// <summary>One kind of row. Tenant kinds are subject to the query filters, the others belong to accounts.</summary>
public interface IRetentionStore
{
    /// <summary>Deletes at most <paramref name="limit"/> rows older than the time and says how many.</summary>
    Task<int> DeleteBatchAsync(RetentionTarget target, DateTimeOffset before, int limit, CancellationToken ct);

    /// <summary>For a dry run: how many rows would be deleted.</summary>
    Task<int> CountAsync(RetentionTarget target, DateTimeOffset before, CancellationToken ct);
}

/// <summary>Deletes in bounded batches with a pause between them, so that no statement holds many locks for long.</summary>
public sealed class BatchedPurge(IRetentionStore store, TimeProvider timeProvider)
{
    public async Task<int> ExecuteAsync(RetentionTarget target, DateTimeOffset before, RetentionLimits limits, CancellationToken ct)
    {
        if (limits.DryRun)
        {
            return await store.CountAsync(target, before, ct);
        }

        var deleted = 0;
        for (var batch = 0; batch < limits.MaxBatchesPerTarget; batch++)
        {
            var count = await store.DeleteBatchAsync(target, before, limits.BatchSize, ct);
            deleted += count;
            if (count < limits.BatchSize)
            {
                break;
            }

            await Task.Delay(limits.PauseBetweenBatches, timeProvider, ct);
        }

        return deleted;
    }
}

/// <summary>Accounts that were never confirmed, and organizations that only they belong to and that have nothing else.</summary>
public interface IAccountPurge
{
    /// <summary>Deletes the organization when its only member is this user and nothing else belongs to it.</summary>
    Task<bool> DeleteEmptyOrganizationAsync(Guid userId, CancellationToken ct);

    /// <summary>Deletes the user when it is still unconfirmed and belongs to no organization.</summary>
    Task<bool> DeleteUnconfirmedUserAsync(Guid userId, DateTimeOffset createdBefore, CancellationToken ct);
}

