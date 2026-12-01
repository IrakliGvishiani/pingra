using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Monitors;

/// <summary>Makes a monitor due. The row lock of the mutation decides between parallel requests.</summary>
public sealed class RequestCheck(OrganizationMutation mutation, IMonitors monitors, MonitorPresenter presenter, TimeProvider timeProvider)
{
    public Task<MonitorDto> ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageMonitors,
        async (_, _) =>
        {
            var monitor = await monitors.FindAsync(id, ct) ?? throw MonitorErrors.NotFound();
            monitor.RequestCheck(timeProvider.GetUtcNow());
            return await presenter.DescribeAsync(monitor, ct);
        },
        ct);
}
