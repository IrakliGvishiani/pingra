using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed class DeleteOrganization(OrganizationMutation mutation, IOrganizations organizations, AuditTrail audit)
{
    public Task ExecuteAsync(CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.DeleteOrganization,
        (organization, _) =>
        {
            organizations.Remove(organization);
            audit.Record("organization.deleted", "organization", organization.Id, organization.Slug);
        },
        ct);
}
