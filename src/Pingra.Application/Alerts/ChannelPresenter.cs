using Pingra.Domain.Alerts;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Alerts;

/// <summary>What the API shows of channels: with the monitors that selected them and the newest test.</summary>
public sealed class ChannelPresenter(IChannelMonitors monitors, ITestDeliveries tests)
{
    public async Task<IReadOnlyList<ChannelDto>> DescribeAsync(IReadOnlyList<AlertChannel> channels, OrganizationRole? role, CancellationToken ct)
    {
        var ids = channels.Select(c => c.Id).ToList();
        var selected = await monitors.FindSelectedAsync(ids, ct);
        var newest = await tests.FindNewestAsync(ids, ct);
        return [.. channels.Select(c => ChannelDto.From(
            c, role, [.. selected[c.Id].Order()], newest.GetValueOrDefault(c.Id) is { } test ? ChannelTestDto.From(test) : null))];
    }

    public async Task<ChannelDto> DescribeAsync(AlertChannel channel, OrganizationRole? role, CancellationToken ct) =>
        (await DescribeAsync([channel], role, ct))[0];
}
