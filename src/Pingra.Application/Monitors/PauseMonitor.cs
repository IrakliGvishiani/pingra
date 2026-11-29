using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

/// <summary>Pausing a paused monitor changes nothing and is not audited.</summary>
public sealed class PauseMonitor(OrganizationMutation mutation, IMonitors monitors, AuditTrail audit, TimeProvider timeProvider)
{
    public Task<MonitorDto> ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageMonitors,
        async (_, _) =>
        {
            var monitor = await monitors.FindAsync(id, ct) ?? throw MonitorErrors.NotFound();
            if (monitor.Pause(timeProvider.GetUtcNow()))
            {
                audit.Record("monitor.paused", "monitor", monitor.Id);
            }

            return MonitorDto.From(monitor);
        },
        ct);
}
