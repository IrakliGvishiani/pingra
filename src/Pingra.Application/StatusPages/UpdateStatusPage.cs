using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.StatusPages;

namespace Pingra.Application.StatusPages;

public sealed class UpdateStatusPage(
    OrganizationMutation mutation, IStatusPages pages, StatusPageInputReader reader, StatusPagePresenter presenter, IUnitOfWork unitOfWork, AuditTrail audit, TimeProvider timeProvider)
{
    public Task<StatusPageDto> ExecuteAsync(Guid id, StatusPageInput input, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageStatusPages,
        async (_, _) =>
        {
            var page = await pages.FindAsync(id, ct) ?? throw StatusPageErrors.NotFound();
            var (slug, details, monitors) = await reader.ReadAsync(input, ct);
            var now = timeProvider.GetUtcNow();
            page.Change(slug, details, now);
            page.ReplaceMonitors(monitors, now);
            audit.Record("status_page.updated", "status_page", page.Id);
            await unitOfWork.SaveAsync(ct);
            return await presenter.DescribeAsync(page, ct);
        },
        ct);
}
