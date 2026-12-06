using Pingra.Application.Checks;
using Pingra.Application.Incidents;
using Pingra.Application.Organizations;
using Pingra.Application.StatusPages;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

/// <summary>Pausing a paused monitor changes nothing and is not audited. A pause shows on status pages at once.</summary>
public sealed class PauseMonitor(
    OrganizationMutation mutation,
    IMonitors monitors,
    IMonitorLock monitorLock,
    IncidentTracker incidents,
    IStatusPageChanges statusPages,
    AuditTrail audit,
    MonitorPresenter presenter,
    TimeProvider timeProvider)
{
    public async Task<MonitorDto> ExecuteAsync(Guid id, CancellationToken ct)
    {
        Guid? changed = null;
        var result = await mutation.RunAsync(
            OrganizationAction.ManageMonitors,
            async organization =>
            {
                changed = null;

                // The same lock as the end of a check, so that no incident opens between looking for one and pausing.
                var monitor = (await monitorLock.LockAsync(id, ct) ? await monitors.FindAsync(id, ct) : null) ?? throw MonitorErrors.NotFound();
                var now = timeProvider.GetUtcNow();
                if (monitor.Pause(now))
                {
                    await incidents.PauseAsync(monitor, now, ct);
                    audit.Record("monitor.paused", "monitor", monitor.Id);
                    changed = organization.Id;
                }

                return await presenter.DescribeAsync(monitor, ct);
            },
            ct);

        if (changed is { } organizationId)
        {
            await statusPages.OrganizationChangedAsync(organizationId, ct);
        }

        return result;
    }
}
