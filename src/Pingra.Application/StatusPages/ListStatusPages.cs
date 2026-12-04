using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.StatusPages;

namespace Pingra.Application.StatusPages;

public sealed class ListStatusPages(IStatusPages pages)
{
    public async Task<IReadOnlyList<StatusPageListItemDto>> ExecuteAsync(CancellationToken ct) =>
        [.. (await pages.ListAsync(ct)).Select(p => new StatusPageListItemDto(p.Id, p.Slug.Value, p.Title, p.IsPublished, p.Monitors.Count, p.UpdatedAt))];
}
