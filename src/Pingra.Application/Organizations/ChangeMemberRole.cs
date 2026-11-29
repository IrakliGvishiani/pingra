using Pingra.Application.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed class ChangeMemberRole(OrganizationMutation mutation, IMemberQueries members, AuditTrail audit, IUnitOfWork unitOfWork)
{
    public Task<MemberDto> ExecuteAsync(Guid userId, string? role, CancellationToken ct)
    {
        var newRole = RoleName.Require(role);
        return mutation.RunAsync(
            OrganizationAction.ChangeRole,
            async (organization, _) =>
            {
                var old = organization.GetMember(userId).Role;
                organization.ChangeRole(userId, newRole);
                audit.Record("member.role_changed", "member", userId, $"{old} -> {newRole}");
                await unitOfWork.SaveAsync(ct);
                return await members.GetAsync(userId, ct) ?? throw OrganizationErrors.MemberNotFound();
            },
            ct);
    }
}
