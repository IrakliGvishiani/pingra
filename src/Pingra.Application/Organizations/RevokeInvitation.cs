using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed class RevokeInvitation(OrganizationMutation mutation, IInvitations invitations, AuditTrail audit, TimeProvider timeProvider)
{
    public Task ExecuteAsync(Guid invitationId, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.RevokeInvitation,
        async (_, _) =>
        {
            var invitation = await invitations.FindAsync(invitationId, ct) ?? throw OrganizationErrors.InvitationNotFound();
            invitation.Revoke(timeProvider.GetUtcNow());
            audit.Record("invitation.revoked", "invitation", invitation.Id);
            return true;
        },
        ct);
}
