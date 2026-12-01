using Pingra.Application.Alerts;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed class DeleteOrganization(OrganizationMutation mutation, IOrganizations organizations, IAlertOutbox outbox, AuditTrail audit)
{
    public Task ExecuteAsync(CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.DeleteOrganization,
        async (organization, _) =>
        {
            await outbox.DeleteAllAsync(ct);
            organizations.Remove(organization);
            audit.Record("organization.deleted", "organization", organization.Id, organization.Slug);
            return true;
        },
        ct);
}
