namespace Pingra.Application.Monitors;

public sealed class GetMonitor(IMonitors monitors)
{
    public async Task<MonitorDto> ExecuteAsync(Guid id, CancellationToken ct) =>
        MonitorDto.From(await monitors.FindAsync(id, ct) ?? throw MonitorErrors.NotFound());
}
