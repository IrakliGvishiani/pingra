using Pingra.Application.Common;

namespace Pingra.Application.Alerts;

public sealed class GetChannel(IAlertChannels channels, ChannelPresenter presenter, ICurrentTenant tenant)
{
    public async Task<ChannelDto> ExecuteAsync(Guid id, CancellationToken ct) =>
        await presenter.DescribeAsync(await channels.FindAsync(id, ct) ?? throw ChannelErrors.NotFound(), tenant.Role, ct);
}
