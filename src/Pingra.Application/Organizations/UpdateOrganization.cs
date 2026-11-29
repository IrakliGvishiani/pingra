using Pingra.Application.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed class UpdateOrganization(OrganizationMutation mutation, IOrganizationQueries queries, AuditTrail audit, IUnitOfWork unitOfWork)
{
    public Task<OrganizationDto> ExecuteAsync(string? name, string? slug, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.UpdateOrganization,
        async (organization, actor) =>
        {
            organization.Update(name, slug);
            audit.Record("organization.updated", "organization", organization.Id);
            await unitOfWork.SaveAsync(ct);
            return (await queries.GetAsync(organization.Id, actor.UserId, ct))!;
        },
        ct);
}
