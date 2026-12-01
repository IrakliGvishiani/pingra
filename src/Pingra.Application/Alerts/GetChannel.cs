using Pingra.Application.Common;

namespace Pingra.Application.Alerts;

public sealed class GetChannel(IAlertChannels channels, ICurrentTenant tenant)
{
    public async Task<ChannelDto> ExecuteAsync(Guid id, CancellationToken ct) =>
        ChannelDto.From(await channels.FindAsync(id, ct) ?? throw ChannelErrors.NotFound(), tenant.Role);
}
