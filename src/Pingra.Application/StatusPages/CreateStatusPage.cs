using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.StatusPages;

namespace Pingra.Application.StatusPages;

public sealed class CreateStatusPage(
    OrganizationMutation mutation,
    IStatusPages pages,
    IPlans plans,
    StatusPageInputReader reader,
    StatusPagePresenter presenter,
    IUnitOfWork unitOfWork,
    AuditTrail audit,
    TimeProvider timeProvider)
{
    public Task<StatusPageDto> ExecuteAsync(StatusPageInput input, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageStatusPages,
        async (organization, _) =>
        {
            var (slug, details, monitors) = await reader.ReadAsync(input, ct);
            // The row lock of the mutation makes "count, then insert" safe against parallel creations.
            (await plans.GetAsync(organization.PlanId, ct)).EnsureRoomForStatusPage(await pages.CountAsync(ct));
            var now = timeProvider.GetUtcNow();
            var page = StatusPage.Create(slug, details, now);
            page.ReplaceMonitors(monitors, now);
            pages.Add(page);
            audit.Record("status_page.created", "status_page", page.Id);
            await unitOfWork.SaveAsync(ct);
            return await presenter.DescribeAsync(page, ct);
        },
        ct);
}
