namespace Pingra.Application.Monitors;

public sealed class GetMonitor(IMonitors monitors, MonitorPresenter presenter)
{
    public async Task<MonitorDto> ExecuteAsync(Guid id, CancellationToken ct) =>
        await presenter.DescribeAsync(await monitors.FindAsync(id, ct) ?? throw MonitorErrors.NotFound(), ct);
}
