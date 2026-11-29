using Pingra.Application.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

/// <summary>The creator becomes Owner, the plan is Free.</summary>
public sealed class CreateOrganization(
    IOrganizations organizations,
    IOrganizationQueries queries,
    ICurrentTenant tenant,
    ICurrentUser currentUser,
    AuditTrail audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<OrganizationDto> ExecuteAsync(string? name, string? slug, CancellationToken ct)
    {
        var userId = currentUser.RequireId();
        var organization = Organization.Create(name, slug, Plan.FreeId, userId, timeProvider.GetUtcNow());
        tenant.Enter(organization.Id, OrganizationRole.Owner);

        return await unitOfWork.InTransactionAsync(
            async () =>
            {
                organizations.Add(organization);
                audit.Record("organization.created", "organization", organization.Id);
                await unitOfWork.SaveAsync(ct);
                return (await queries.GetAsync(organization.Id, userId, ct))!;
            },
            ct);
    }
}
