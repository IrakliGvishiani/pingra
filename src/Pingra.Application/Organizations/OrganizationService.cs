using Pingra.Application.Common;
using Pingra.Application.Email;
using Pingra.Domain.Auditing;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

/// <summary>
/// Organization use cases. Mutations lock the organization row and check the actor's current role under that
/// lock, so a concurrent demotion or removal cannot be raced (the endpoint policies are the first check).
/// </summary>
public sealed class OrganizationService(
    IOrganizationStore store,
    ICurrentTenant tenant,
    ICurrentUser currentUser,
    ITokenGenerator tokens,
    IEmailQueue emails,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private Guid UserId => currentUser.Id ?? throw new InvalidOperationException("No authenticated user.");

    private Guid TenantId => tenant.OrganizationId ?? throw new InvalidOperationException("No tenant selected.");

    public async Task<OrganizationDto> CreateAsync(string? name, string? slug, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var organization = Organization.Create(name, slug, Plan.FreeId, UserId, now);
        tenant.Enter(organization.Id, OrganizationRole.Owner);

        return await unitOfWork.InTransactionAsync(
            async () =>
            {
                store.Add(organization);
                Audit("organization.created", "organization", organization.Id, null);
                await store.SaveAsync(ct);
                return (await store.GetAsync(organization.Id, UserId, ct))!;
            },
            ct);
    }

    public Task<PagedResult<OrganizationSummaryDto>> ListOwnAsync(PageRequest page, CancellationToken ct) =>
        store.ListOwnAsync(UserId, page, ct);

    public async Task<OrganizationDto> GetAsync(CancellationToken ct) =>
        await store.GetAsync(TenantId, UserId, ct) ?? throw OrganizationNotFound();

    public Task<OrganizationDto> UpdateAsync(string? name, string? slug, CancellationToken ct) =>
        MutateAsync(
            OrganizationAction.UpdateOrganization,
            async (organization, _) =>
            {
                organization.Update(name, slug);
                Audit("organization.updated", "organization", organization.Id, null);
                await store.SaveAsync(ct);
                return (await store.GetAsync(organization.Id, UserId, ct))!;
            },
            ct);

    public Task DeleteAsync(CancellationToken ct) => MutateAsync(
        OrganizationAction.DeleteOrganization,
        (organization, _) =>
        {
            store.Remove(organization);
            Audit("organization.deleted", "organization", organization.Id, organization.Slug);
            return Task.FromResult(true);
        },
        ct);

    public Task<PagedResult<MemberDto>> ListMembersAsync(PageRequest page, CancellationToken ct) => store.ListMembersAsync(page, ct);

    public async Task<MemberDto> GetMemberAsync(Guid userId, CancellationToken ct) =>
        await store.GetMemberAsync(userId, ct)
        ?? throw DomainException.NotFound(ErrorCodes.MemberNotFound, "The user is not a member of this organization.");

    public Task<MemberDto> ChangeRoleAsync(Guid userId, string? role, CancellationToken ct)
    {
        var newRole = ParseRole(role);
        return MutateAsync(
            OrganizationAction.ChangeRole,
            async (organization, _) =>
            {
                var old = organization.GetMember(userId).Role;
                organization.ChangeRole(userId, newRole);
                Audit("member.role_changed", "member", userId, $"{old} -> {newRole}");
                await store.SaveAsync(ct);
                return await GetMemberAsync(userId, ct);
            },
            ct);
    }

    public Task RemoveMemberAsync(Guid userId, CancellationToken ct) => MutateAsync(
        OrganizationAction.RemoveMember,
        (organization, actor) =>
        {
            if (!OrganizationPermissions.CanRemove(actor.Role, organization.GetMember(userId).Role))
            {
                throw DomainException.Forbidden();
            }

            organization.RemoveMember(userId);
            Audit("member.removed", "member", userId, null);
            return Task.FromResult(true);
        },
        ct);

    public Task TransferOwnershipAsync(Guid? userId, CancellationToken ct)
    {
        if (userId is null)
        {
            throw DomainException.Invalid(new FieldError("userId", ErrorCodes.Required, "This field is required."));
        }

        return MutateAsync(
            OrganizationAction.TransferOwnership,
            (organization, _) =>
            {
                organization.TransferOwnership(UserId, userId.Value);
                Audit("organization.ownership_transferred", "member", userId.Value, null);
                return Task.FromResult(true);
            },
            ct);
    }

    public Task<PagedResult<InvitationDto>> ListInvitationsAsync(PageRequest page, CancellationToken ct) =>
        store.ListInvitationsAsync(page, timeProvider.GetUtcNow(), ct);

    public async Task<InvitationDto> InviteAsync(string? email, string? role, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        EmailAddress.Parse(email, "email", errors);
        if (!TryParseRole(role, out var invitedRole))
        {
            errors.Add(RoleError());
        }

        FieldRules.ThrowIfAny(errors);

        var token = tokens.Create();
        var now = timeProvider.GetUtcNow();
        var invitation = OrganizationInvitation.Create(email, invitedRole, tokens.Hash(token), UserId, now);

        var organizationName = await MutateAsync(
            OrganizationAction.Invite,
            async (organization, actor) =>
            {
                if (!OrganizationPermissions.CanInvite(actor.Role, invitedRole))
                {
                    throw DomainException.Forbidden();
                }

                if (await store.IsMemberEmailAsync(invitation.NormalizedEmail, ct))
                {
                    throw DomainException.Conflict(ErrorCodes.AlreadyMember, "The user is already a member of this organization.");
                }

                if (await store.FindOpenInvitationAsync(invitation.NormalizedEmail, ct) is { } open)
                {
                    if (!open.IsExpired(now))
                    {
                        throw DomainException.Conflict(ErrorCodes.InvitationPending, "There is already a pending invitation for this address.");
                    }

                    // Saved on its own: the unique index allows one open invitation per address.
                    open.Revoke(now);
                    await store.SaveAsync(ct);
                }

                store.Add(invitation);
                Audit("invitation.created", "invitation", invitation.Id, invitedRole.ToString());
                return organization.Name;
            },
            ct);

        // Only after the commit, so nobody receives a link to an invitation that does not exist.
        emails.Enqueue(new EmailJob.Invitation(invitation.Email, organizationName, invitedRole.ToString(), token));
        return new InvitationDto(
            invitation.Id, invitation.Email, invitedRole.ToString(), "Pending", invitation.InvitedBy, invitation.CreatedAt, invitation.ExpiresAt);
    }

    public Task RevokeInvitationAsync(Guid invitationId, CancellationToken ct) => MutateAsync(
        OrganizationAction.RevokeInvitation,
        async (_, _) =>
        {
            var invitation = await store.FindInvitationAsync(invitationId, ct) ?? throw InvitationNotFound();
            invitation.Revoke(timeProvider.GetUtcNow());
            Audit("invitation.revoked", "invitation", invitation.Id, null);
            return true;
        },
        ct);

    /// <summary>
    /// The caller is not a member yet. Outside a tenant the query filter only shows invitations addressed to the
    /// caller's own email, so a link that was forwarded to someone else is simply not found.
    /// </summary>
    public async Task<OrganizationDto> AcceptInvitationAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token))
        {
            throw DomainException.Invalid(new FieldError("token", ErrorCodes.Required, "This field is required."));
        }

        var hash = tokens.Hash(token);
        var organizationId = await store.FindInvitationOrganizationAsync(hash, ct) ?? throw InvitationNotFound();
        tenant.Enter(organizationId, OrganizationRole.Viewer);

        return await unitOfWork.InTransactionAsync(
            async () =>
            {
                var organization = await store.LoadForUpdateAsync(organizationId, ct) ?? throw InvitationNotFound();
                var invitation = await store.FindInvitationByHashAsync(hash, ct) ?? throw InvitationNotFound();
                var now = timeProvider.GetUtcNow();
                invitation.Accept(now);
                organization.AddMember(UserId, invitation.Role, now);
                Audit("invitation.accepted", "invitation", invitation.Id, null);
                await store.SaveAsync(ct);
                return (await store.GetAsync(organizationId, UserId, ct))!;
            },
            ct);
    }

    private Task<T> MutateAsync<T>(
        OrganizationAction action, Func<Organization, OrganizationMember, Task<T>> work, CancellationToken ct) =>
        unitOfWork.InTransactionAsync(
            async () =>
            {
                var organization = await store.LoadForUpdateAsync(TenantId, ct) ?? throw OrganizationNotFound();
                var actor = organization.FindMember(UserId) ?? throw OrganizationNotFound();
                return OrganizationPermissions.Can(actor.Role, action)
                    ? await work(organization, actor)
                    : throw DomainException.Forbidden();
            },
            ct);

    private void Audit(string action, string entity, Guid entityId, string? details) =>
        store.Add(AuditLogEntry.Create(UserId, action, entity, entityId, details, timeProvider.GetUtcNow()));

    private static OrganizationRole ParseRole(string? role) =>
        TryParseRole(role, out var parsed) ? parsed : throw DomainException.Invalid(RoleError());

    /// <summary>By exact name only; Enum.TryParse alone would also accept numbers.</summary>
    private static bool TryParseRole(string? value, out OrganizationRole role) =>
        Enum.TryParse(value, out role) && string.Equals(role.ToString(), value, StringComparison.Ordinal) && Enum.IsDefined(role);

    private static FieldError RoleError() =>
        new("role", ErrorCodes.InvalidValue, "Must be one of Owner, Admin, Member, Viewer.");

    private static DomainException OrganizationNotFound() => DomainException.NotFound(ErrorCodes.NotFound, "Not found.");

    private static DomainException InvitationNotFound() =>
        DomainException.NotFound(ErrorCodes.InvitationNotFound, "The invitation does not exist.");
}
