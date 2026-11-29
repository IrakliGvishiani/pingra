using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

/// <summary>Any member may leave. The organization refuses it for the last Owner.</summary>
public sealed class LeaveOrganization(OrganizationMutation mutation, AuditTrail audit)
{
    public Task ExecuteAsync(CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.Leave,
        (organization, actor) =>
        {
            organization.RemoveMember(actor.UserId);
            audit.Record("member.left", "member", actor.UserId);
        },
        ct);
}
