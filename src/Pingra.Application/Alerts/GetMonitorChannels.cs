using Pingra.Application.Monitors;

namespace Pingra.Application.Alerts;

/// <summary>The channels a monitor selected.</summary>
public sealed class GetMonitorChannels(IMonitors monitors, IMonitorChannels selection)
{
    public async Task<IReadOnlyList<Guid>> ExecuteAsync(Guid monitorId, CancellationToken ct) =>
        await monitors.FindAsync(monitorId, ct) is null
            ? throw MonitorErrors.NotFound()
            : await selection.FindSelectedAsync(monitorId, ct);
}
