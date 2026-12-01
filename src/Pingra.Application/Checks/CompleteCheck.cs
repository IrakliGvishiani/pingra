using Pingra.Application.Common;
using Pingra.Application.Incidents;
using Pingra.Domain.Checks;

namespace Pingra.Application.Checks;

/// <summary>
/// Writes the result of a check and what it means for the monitor, its incident and the outbox, in one transaction or not at
/// all. The row lock makes
/// the decision of the monitor (does the lease still hold, are the settings the same) final.
/// </summary>
public sealed class CompleteCheck(
    IUnitOfWork unitOfWork, IMonitorLock monitorLock, ICheckStore store, IncidentTracker incidents, IJitterSource jitter, TimeProvider timeProvider)
{
    public Task<CheckCompletion> ExecuteAsync(
        Guid monitorId, int settingsVersion, string workerId, CheckOutcome outcome, CancellationToken ct) =>
        unitOfWork.InTransactionAsync(
            async () =>
            {
                var monitor = await monitorLock.LockAsync(monitorId, ct) ? await store.FindAsync(monitorId, ct) : null;
                if (monitor is null)
                {
                    return new CheckCompletion(CompletionStatus.MonitorGone);
                }

                var now = timeProvider.GetUtcNow(); // after waiting for the lock
                var completion = monitor.CompleteCheck(workerId, settingsVersion, outcome, now, jitter.Next());
                if (completion.Status is CompletionStatus.Recorded)
                {
                    store.Add(CheckResult.Create(monitor, outcome, workerId, now));
                    await incidents.ApplyAsync(monitor, completion, outcome, now, ct);
                }

                return completion;
            },
            ct);
}
