using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.StatusPages;

namespace Pingra.Application.StatusPages;

public sealed class DeleteStatusPage(OrganizationMutation mutation, IStatusPages pages, AuditTrail audit)
{
    public Task ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageStatusPages,
        async (_, _) =>
        {
            var page = await pages.FindAsync(id, ct) ?? throw StatusPageErrors.NotFound();
            pages.Remove(page);
            audit.Record("status_page.deleted", "status_page", page.Id);
            return true;
        },
        ct);
}
