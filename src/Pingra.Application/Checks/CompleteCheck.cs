using Pingra.Application.Common;
using Pingra.Application.Incidents;
using Pingra.Application.StatusPages;
using Pingra.Domain.Checks;

namespace Pingra.Application.Checks;

/// <summary>
/// Writes the result of a check and what it means for the monitor, its incident and the outbox, in one transaction or not at
/// all. The row lock makes the decision of the monitor (does the lease still hold, are the settings the same) final. When an
/// incident opened or closed, status pages are told after the commit.
/// </summary>
public sealed class CompleteCheck(
    IUnitOfWork unitOfWork,
    IMonitorLock monitorLock,
    ICheckStore store,
    IncidentTracker incidents,
    IStatusPageChanges statusPages,
    IJitterSource jitter,
    TimeProvider timeProvider)
{
    public async Task<CheckCompletion> ExecuteAsync(
        Guid monitorId, int settingsVersion, string workerId, CheckOutcome outcome, CancellationToken ct)
    {
        Guid? changed = null;
        var result = await unitOfWork.InTransactionAsync(
            async () =>
            {
                changed = null; // the transaction may run again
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
                    if (await incidents.ApplyAsync(monitor, completion, outcome, now, ct))
                    {
                        changed = monitor.OrganizationId;
                    }
                }

                return completion;
            },
            ct);

        if (changed is { } organization)
        {
            await statusPages.OrganizationChangedAsync(organization, ct);
        }

        return result;
    }
}
