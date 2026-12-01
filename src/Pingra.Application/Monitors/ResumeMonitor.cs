using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

/// <summary>Resuming an active monitor changes nothing and is not audited.</summary>
public sealed class ResumeMonitor(
    OrganizationMutation mutation, IMonitors monitors, AuditTrail audit, MonitorPresenter presenter, TimeProvider timeProvider)
{
    public Task<MonitorDto> ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageMonitors,
        async (_, _) =>
        {
            var monitor = await monitors.FindAsync(id, ct) ?? throw MonitorErrors.NotFound();
            if (monitor.Resume(timeProvider.GetUtcNow()))
            {
                audit.Record("monitor.resumed", "monitor", monitor.Id);
            }

            return await presenter.DescribeAsync(monitor, ct);
        },
        ct);
}
