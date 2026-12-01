using Pingra.Application.Checks;
using Pingra.Application.Incidents;
using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

/// <summary>Pausing a paused monitor changes nothing and is not audited.</summary>
public sealed class PauseMonitor(
    OrganizationMutation mutation,
    IMonitors monitors,
    IMonitorLock monitorLock,
    IncidentTracker incidents,
    AuditTrail audit,
    MonitorPresenter presenter,
    TimeProvider timeProvider)
{
    public Task<MonitorDto> ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageMonitors,
        async (_, _) =>
        {
            // The same lock as the end of a check, so that no incident opens between looking for one and pausing.
            var monitor = (await monitorLock.LockAsync(id, ct) ? await monitors.FindAsync(id, ct) : null) ?? throw MonitorErrors.NotFound();
            var now = timeProvider.GetUtcNow();
            if (monitor.Pause(now))
            {
                await incidents.PauseAsync(monitor, now, ct);
                audit.Record("monitor.paused", "monitor", monitor.Id);
            }

            return await presenter.DescribeAsync(monitor, ct);
        },
        ct);
}
