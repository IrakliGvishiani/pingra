using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Domain.Checks;
using Pingra.Infrastructure.Hosting;
using Pingra.Worker.Observability;

namespace Pingra.Worker.Checks;

/// <summary>
/// One claimed monitor in a scope of its own. Enters the tenant of the monitor without a user, so that everything it
/// reads and writes is limited to that organization by the same filters as a request.
/// </summary>
public sealed partial class MonitorCheckJob(
    ICurrentTenant tenant,
    ICheckStore store,
    RunCheck run,
    CompleteCheck complete,
    CheckMetrics metrics,
    WorkerIdentity worker,
    TimeProvider time,
    ILogger<MonitorCheckJob> logger)
{
    /// <summary>The executor keeps the timeout of the monitor. This only guards against an executor that does not, and ends before the lease.</summary>
    private static readonly TimeSpan _margin = TimeSpan.FromSeconds(15);

    public async Task<CheckCompletion> ExecuteAsync(ClaimedMonitor claimed, CancellationToken ct)
    {
        metrics.Started(time.GetUtcNow() - claimed.NextRunAt);
        using var activity = PingraActivity.Source.StartActivity("check");
        activity?.SetTag("pingra.monitor_id", claimed.Id);
        tenant.EnterAsSystem(claimed.OrganizationId);
        var monitor = await store.ReadAsync(claimed.Id, ct);
        if (monitor is null)
        {
            return new CheckCompletion(CompletionStatus.MonitorGone);
        }

        var started = time.GetTimestamp();
        var outcome = await CheckAsync(monitor, ct);
        metrics.Completed(outcome, time.GetElapsedTime(started));
        return await complete.ExecuteAsync(monitor.Id, monitor.SettingsVersion, worker.Id, outcome, ct);
    }

    private async Task<CheckOutcome> CheckAsync(Domain.Monitors.Monitor monitor, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(monitor.TimeoutSeconds) + _margin, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        try
        {
            return await run.ExecuteAsync(monitor, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return CheckOutcome.Failed(new CheckFailure(CheckErrorType.Timeout, "The check did not end in time."));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A fault of ours is a result, too. The type only: messages can contain parts of URLs, headers and bodies.
            LogInternalError(logger, monitor.Id, worker.Id, e.GetType().Name);
            return CheckOutcome.Broken;
        }
    }

    [LoggerMessage(EventId = 1210, Level = LogLevel.Error,
        Message = "Internal error in the check of monitor {MonitorId} on worker {WorkerId} ({ExceptionType})")]
    private static partial void LogInternalError(ILogger logger, Guid monitorId, string workerId, string exceptionType);
}
