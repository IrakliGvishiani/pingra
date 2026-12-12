using Microsoft.Extensions.Options;
using Pingra.Application.Analytics;
using Pingra.Application.Common;
using Pingra.Domain.Analytics;
using Pingra.Worker.Observability;

namespace Pingra.Worker.Analytics;

/// <summary>
/// One run of the retention: for each organization inside its tenant, then for accounts. Raw results are deleted only
/// before the time from which rollups are computed again, so nothing is deleted that is not rolled up.
/// </summary>
public sealed partial class RetentionRun(
    IServiceScopeFactory scopes,
    RollupSchedule schedule,
    IOptions<RetentionOptions> options,
    RetentionMetrics metrics,
    WorkerIdentity worker,
    TimeProvider time,
    ILogger<RetentionRun> logger)
{
    /// <summary>Rows deleted (or, in a dry run, found) for each kind. Empty when another worker holds the job.</summary>
    public async Task<IReadOnlyDictionary<string, int>> ExecuteAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var counts = new Dictionary<string, int>();
        await using var scope = scopes.CreateAsyncScope();
        var leases = scope.ServiceProvider.GetRequiredService<IJobLeases>();
        var directory = scope.ServiceProvider.GetRequiredService<ITenantDirectory>();
        var now = time.GetUtcNow();
        if (!await leases.TryAcquireAsync(JobNames.Retention, worker.Id, now, settings.Lease, ct))
        {
            return counts;
        }

        try
        {
            var limits = new RetentionLimits(settings.BatchSize, settings.PauseBetweenBatches, settings.MaxBatchesPerTarget, settings.DryRun);
            var rolledUp = schedule.RawDeletableBefore(await leases.ReadWatermarkAsync(JobNames.Rollups, ct));
            foreach (var organization in await directory.ListOrganizationsAsync(ct))
            {
                var raw = now.AddDays(-organization.RawRetentionDays);
                var targets = new List<(RetentionTarget, DateTimeOffset)>
                {
                    (RetentionTarget.HourlyRollups, now.AddDays(-settings.HourlyRollupDays)),
                    (RetentionTarget.DailyRollups, now.AddDays(-settings.DailyRollupDays)),
                    (RetentionTarget.TerminalDeliveries, now.AddDays(-settings.DeliveryDays)),
                    (RetentionTarget.TestDeliveries, now.AddDays(-settings.TestDeliveryDays)),
                    (RetentionTarget.ResolvedIncidents, now.AddDays(-settings.ResolvedIncidentDays)),
                    (RetentionTarget.RequestRuns, raw), // the history of the request runner, as long as raw results
                };

                // Never before the rollups: without a watermark nothing raw is deleted.
                if (rolledUp is { } limit)
                {
                    targets.Insert(0, (RetentionTarget.RawResults, raw < limit ? raw : limit));
                }

                await PurgeAsync(organization.Id, targets, limits, counts, ct);
            }

            await PurgeAsync(
                null,
                [(RetentionTarget.RefreshTokens, now.AddDays(-settings.ExpiredTokenDays)), (RetentionTarget.OneTimeTokens, now.AddDays(-settings.ExpiredTokenDays))],
                limits,
                counts,
                ct);
            counts["UnconfirmedAccounts"] = await PurgeAccountsAsync(directory, now.AddDays(-settings.UnconfirmedAccountDays), settings, ct);
        }
        finally
        {
            await leases.ReleaseAsync(JobNames.Retention, worker.Id, CancellationToken.None);
        }

        foreach (var (target, count) in counts)
        {
            LogCount(logger, target, count, settings.DryRun ? "would be deleted" : "deleted", worker.Id);
            if (!settings.DryRun)
            {
                metrics.Deleted(target, count);
            }
        }

        return counts;
    }

    private async Task PurgeAsync(
        Guid? organizationId, List<(RetentionTarget Target, DateTimeOffset Before)> targets, RetentionLimits limits, Dictionary<string, int> counts, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (organizationId is { } id)
        {
            scope.ServiceProvider.GetRequiredService<ICurrentTenant>().EnterAsSystem(id);
        }

        var purge = scope.ServiceProvider.GetRequiredService<BatchedPurge>();
        foreach (var (target, before) in targets)
        {
            counts[target.ToString()] = counts.GetValueOrDefault(target.ToString()) + await purge.ExecuteAsync(target, before, limits, ct);
        }
    }

    /// <summary>An account goes only with organizations that it alone belongs to and that have nothing else.</summary>
    private async Task<int> PurgeAccountsAsync(ITenantDirectory directory, DateTimeOffset createdBefore, RetentionOptions settings, CancellationToken ct)
    {
        var accounts = await directory.FindUnconfirmedAccountsAsync(createdBefore, settings.BatchSize, ct);
        if (settings.DryRun)
        {
            return accounts.Count;
        }

        var deleted = 0;
        foreach (var account in accounts)
        {
            foreach (var organizationId in account.OrganizationIds)
            {
                await using var tenantScope = scopes.CreateAsyncScope();
                tenantScope.ServiceProvider.GetRequiredService<ICurrentTenant>().EnterAsSystem(organizationId);
                await tenantScope.ServiceProvider.GetRequiredService<IAccountPurge>().DeleteEmptyOrganizationAsync(account.UserId, ct);
            }

            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<IAccountPurge>().DeleteUnconfirmedUserAsync(account.UserId, createdBefore, ct))
            {
                deleted++;
            }
        }

        return deleted;
    }

    [LoggerMessage(EventId = 1510, Level = LogLevel.Information, Message = "Retention {Target}: {Count} rows {Mode}, worker {WorkerId}")]
    private static partial void LogCount(ILogger logger, string target, int count, string mode, string workerId);
}
