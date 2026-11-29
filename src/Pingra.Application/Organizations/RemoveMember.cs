using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed class RemoveMember(OrganizationMutation mutation, AuditTrail audit)
{
    public Task ExecuteAsync(Guid userId, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.RemoveMember,
        (organization, actor) =>
        {
            if (!OrganizationPermissions.CanRemove(actor.Role, organization.GetMember(userId).Role))
            {
                throw DomainException.Forbidden();
            }

            organization.RemoveMember(userId);
            audit.Record("member.removed", "member", userId);
        },
        ct);
}
