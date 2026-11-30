using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Domain.Checks;

namespace Pingra.Worker.Checks;

/// <summary>
/// One claimed monitor in a scope of its own. Enters the tenant of the monitor without a user, so that everything it
/// reads and writes is limited to that organization by the same filters as a request.
/// </summary>
public sealed class MonitorCheckJob(
    ICurrentTenant tenant, ICheckStore store, RunCheck run, CompleteCheck complete, WorkerIdentity worker, TimeProvider time)
{
    /// <summary>The executor keeps the timeout of the monitor. This only guards against an executor that does not, and ends before the lease.</summary>
    private static readonly TimeSpan _margin = TimeSpan.FromSeconds(15);

    public async Task<CheckCompletion> ExecuteAsync(ClaimedMonitor claimed, CancellationToken ct)
    {
        tenant.EnterAsSystem(claimed.OrganizationId);
        var monitor = await store.ReadAsync(claimed.Id, ct);
        if (monitor is null)
        {
            return new CheckCompletion(CompletionStatus.MonitorGone);
        }

        var outcome = await CheckAsync(monitor, ct);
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
    }
}
