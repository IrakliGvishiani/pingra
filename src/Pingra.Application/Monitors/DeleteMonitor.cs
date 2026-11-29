using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

public sealed class DeleteMonitor(OrganizationMutation mutation, IMonitors monitors, AuditTrail audit)
{
    public Task ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageMonitors,
        async (_, _) =>
        {
            var monitor = await monitors.FindAsync(id, ct) ?? throw MonitorErrors.NotFound();
            monitors.Remove(monitor);
            audit.Record("monitor.deleted", "monitor", monitor.Id);
            return true;
        },
        ct);
}
