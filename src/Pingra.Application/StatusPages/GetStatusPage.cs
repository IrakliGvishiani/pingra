using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.StatusPages;

namespace Pingra.Application.StatusPages;

public sealed class GetStatusPage(IStatusPages pages, StatusPagePresenter presenter)
{
    public async Task<StatusPageDto> ExecuteAsync(Guid id, CancellationToken ct) =>
        await presenter.DescribeAsync(await pages.FindAsync(id, ct) ?? throw StatusPageErrors.NotFound(), ct);
}
