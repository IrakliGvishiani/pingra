using Pingra.Application.Common;

namespace Pingra.Application.Alerts;

public sealed class ListChannels(IAlertChannels channels, ICurrentTenant tenant)
{
    public async Task<PagedResult<ChannelDto>> ExecuteAsync(PageRequest page, CancellationToken ct)
    {
        var result = await channels.ListAsync(page, ct);
        return new PagedResult<ChannelDto>(
            [.. result.Items.Select(c => ChannelDto.From(c, tenant.Role))], result.Page, result.PageSize, result.TotalCount);
    }
}
