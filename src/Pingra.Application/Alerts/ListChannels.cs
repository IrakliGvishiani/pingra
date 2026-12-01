using Pingra.Application.Common;

namespace Pingra.Application.Alerts;

public sealed class ListChannels(IAlertChannels channels, ChannelPresenter presenter, ICurrentTenant tenant)
{
    public async Task<PagedResult<ChannelDto>> ExecuteAsync(PageRequest page, CancellationToken ct)
    {
        var result = await channels.ListAsync(page, ct);
        return new PagedResult<ChannelDto>(
            await presenter.DescribeAsync(result.Items, tenant.Role, ct), result.Page, result.PageSize, result.TotalCount);
    }
}
