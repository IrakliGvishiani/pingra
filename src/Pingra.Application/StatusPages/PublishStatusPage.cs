using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.StatusPages;

namespace Pingra.Application.StatusPages;

public sealed class PublishStatusPage(OrganizationMutation mutation, IStatusPages pages, StatusPagePresenter presenter, AuditTrail audit, TimeProvider timeProvider)
{
    public Task<StatusPageDto> ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageStatusPages,
        async (_, _) =>
        {
            var page = await pages.FindAsync(id, ct) ?? throw StatusPageErrors.NotFound();
            page.Publish(timeProvider.GetUtcNow());
            audit.Record("status_page.published", "status_page", page.Id);
            return await presenter.DescribeAsync(page, ct);
        },
        ct);
}
