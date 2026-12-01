using Pingra.Application.Incidents;

namespace Pingra.Application.Monitors;

/// <summary>What the API shows of a monitor, with its open incident.</summary>
public sealed class MonitorPresenter(IIncidents incidents)
{
    public async Task<MonitorDto> DescribeAsync(Monitor monitor, CancellationToken ct) =>
        // Inside a change the incident may have been resolved just now.
        MonitorDto.From(monitor, await incidents.FindOpenAsync(monitor.Id, ct) is { IsOpen: true } open ? open.Id : null);
}
