using Microsoft.Extensions.Options;
using Pingra.Application.Analytics;
using Pingra.Application.Common;
using Pingra.Domain.Analytics;

namespace Pingra.Worker.Analytics;

/// <summary>
/// One run of the rollups: takes the job, then works off batches of raw results until the watermark is current or the
/// run is long enough. Each organization is computed inside its own tenant and its own transaction.
/// </summary>
public sealed partial class RollupRun(
    IServiceScopeFactory scopes,
    RollupSchedule schedule,
    IOptions<RollupOptions> options,
    WorkerIdentity worker,
    TimeProvider time,
    ILogger<RollupRun> logger)
{
    /// <summary>How many batches were done. Zero when another worker holds the job.</summary>
    public async Task<int> ExecuteAsync(CancellationToken ct)
    {
        var settings = options.Value;
        await using var scope = scopes.CreateAsyncScope();
        var leases = scope.ServiceProvider.GetRequiredService<IJobLeases>();
        var directory = scope.ServiceProvider.GetRequiredService<ITenantDirectory>();
        if (!await leases.TryAcquireAsync(JobNames.Rollups, worker.Id, time.GetUtcNow(), settings.Lease, ct))
        {
            return 0;
        }

        // Up to the start of the run. A later time would always leave another sliver, and the run would never end.
        var until = time.GetUtcNow();
        var done = 0;
        try
        {
            for (; done < settings.MaxBatchesPerRun; done++)
            {
                var watermark = await leases.ReadWatermarkAsync(JobNames.Rollups, ct);
                var earliest = watermark is null ? await directory.FindEarliestResultAsync(ct) : null;
                if (schedule.NextBatch(watermark, earliest, until) is not { } batch)
                {
                    break;
                }

                var hours = 0;
                foreach (var organization in await directory.ListOrganizationsAsync(ct))
                {
                    hours += await RollUpAsync(organization.Id, batch, ct);
                }

                // Lost to another worker meanwhile: it does the rest.
                if (!await leases.AdvanceWatermarkAsync(JobNames.Rollups, worker.Id, batch.To, time.GetUtcNow(), ct)
                    || !await leases.TryAcquireAsync(JobNames.Rollups, worker.Id, time.GetUtcNow(), settings.Lease, ct))
                {
                    LogLeaseLost(logger, worker.Id);
                    return done + 1;
                }

                LogBatch(logger, batch.From, batch.To, hours, worker.Id);
            }
        }
        finally
        {
            await leases.ReleaseAsync(JobNames.Rollups, worker.Id, CancellationToken.None);
        }

        return done;
    }

    private async Task<int> RollUpAsync(Guid organizationId, RollupBatch batch, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().EnterAsSystem(organizationId);
        return await scope.ServiceProvider.GetRequiredService<RollUpPeriod>().ExecuteAsync(batch, ct);
    }

    [LoggerMessage(EventId = 1500, Level = LogLevel.Information, Message = "Rolled up {From:O} to {To:O}: {Hours} hours, worker {WorkerId}")]
    private static partial void LogBatch(ILogger logger, DateTimeOffset from, DateTimeOffset to, int hours, string workerId);

    [LoggerMessage(EventId = 1501, Level = LogLevel.Warning, Message = "Worker {WorkerId} lost the rollup job during a run")]
    private static partial void LogLeaseLost(ILogger logger, string workerId);
}
