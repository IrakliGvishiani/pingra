using Pingra.Application.Common;
using Pingra.Application.Email;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

public sealed class InviteMember(
    OrganizationMutation mutation,
    IInvitations invitations,
    IMemberQueries members,
    ICurrentUser currentUser,
    ITokenGenerator tokens,
    IEmailQueue emails,
    AuditTrail audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<InvitationDto> ExecuteAsync(string? email, string? role, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        EmailAddress.Parse(email, "email", errors);
        if (!RoleName.TryParse(role, out var invitedRole))
        {
            errors.Add(RoleName.Error);
        }

        FieldRules.ThrowIfAny(errors);

        var token = tokens.Create();
        var now = timeProvider.GetUtcNow();
        var invitation = OrganizationInvitation.Create(email, invitedRole, tokens.Hash(token), currentUser.RequireId(), now);

        var organizationName = await mutation.RunAsync(
            OrganizationAction.Invite,
            async (organization, actor) =>
            {
                if (!OrganizationPermissions.CanInvite(actor.Role, invitedRole))
                {
                    throw DomainException.Forbidden();
                }

                await EnsureInvitableAsync(invitation.NormalizedEmail, now, ct);
                invitations.Add(invitation);
                audit.Record("invitation.created", "invitation", invitation.Id, invitedRole.ToString());
                return organization.Name;
            },
            ct);

        // Only after the commit, so nobody receives a link to an invitation that does not exist.
        emails.Enqueue(new EmailJob.Invitation(invitation.Email, organizationName, invitedRole.ToString(), token));
        return new InvitationDto(
            invitation.Id, invitation.Email, invitedRole.ToString(), "Pending", invitation.InvitedBy, invitation.CreatedAt, invitation.ExpiresAt);
    }

    private async Task EnsureInvitableAsync(string normalizedEmail, DateTimeOffset now, CancellationToken ct)
    {
        if (await members.HasEmailAsync(normalizedEmail, ct))
        {
            throw DomainException.Conflict(ErrorCodes.AlreadyMember, "The user is already a member of this organization.");
        }

        if (await invitations.FindOpenAsync(normalizedEmail, ct) is { } open)
        {
            if (!open.IsExpired(now))
            {
                throw DomainException.Conflict(ErrorCodes.InvitationPending, "There is already a pending invitation for this address.");
            }

            // Saved on its own: the unique index allows one open invitation per address.
            open.Revoke(now);
            await unitOfWork.SaveAsync(ct);
        }
    }
}
