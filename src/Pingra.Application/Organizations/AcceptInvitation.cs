using Pingra.Application.Common;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

/// <summary>
/// The caller is not a member yet, so this is no OrganizationMutation. Outside a tenant the query filter only shows
/// invitations addressed to the caller's own email, so a link that was forwarded to someone else is simply not found.
/// </summary>
public sealed class AcceptInvitation(
    IOrganizations organizations,
    IOrganizationQueries queries,
    IInvitations invitations,
    ICurrentTenant tenant,
    ICurrentUser currentUser,
    ITokenGenerator tokens,
    AuditTrail audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<OrganizationDto> ExecuteAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token))
        {
            throw DomainException.Invalid(new FieldError("token", ErrorCodes.Required, "This field is required."));
        }

        var hash = tokens.Hash(token);
        var organizationId = await invitations.FindOrganizationAsync(hash, ct) ?? throw OrganizationErrors.InvitationNotFound();
        tenant.Enter(organizationId, OrganizationRole.Viewer);

        return await unitOfWork.InTransactionAsync(
            async () =>
            {
                var organization = await organizations.LoadForUpdateAsync(organizationId, ct)
                    ?? throw OrganizationErrors.InvitationNotFound();
                var invitation = await invitations.FindByHashAsync(hash, ct) ?? throw OrganizationErrors.InvitationNotFound();
                var userId = currentUser.RequireId();
                var now = timeProvider.GetUtcNow();
                invitation.Accept(now);
                organization.AddMember(userId, invitation.Role, now);
                audit.Record("invitation.accepted", "invitation", invitation.Id);
                await unitOfWork.SaveAsync(ct);
                return (await queries.GetAsync(organizationId, userId, ct))!;
            },
            ct);
    }
}
