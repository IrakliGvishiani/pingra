using Pingra.Api.RateLimiting;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Pingra.Api.Auth;
using Pingra.Api.Diagnostics;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Api.Organizations;

public sealed record CreateOrganizationRequest(string? Name, string? Slug);

/// <summary>A null or missing property stays unchanged.</summary>
public sealed record UpdateOrganizationRequest(string? Name, string? Slug);

public sealed record ChangeRoleRequest(string? Role);

public sealed record TransferOwnershipRequest(Guid? UserId);

public sealed record InviteRequest(string? Email, string? Role);

public static class OrganizationEndpoints
{
    /// <summary>Every tenant endpoint lives under this prefix.</summary>
    public const string TenantPrefix = "/organizations/{orgId:guid}";

    public static void MapOrganizationEndpoints(this RouteGroupBuilder api)
    {
        MapOwn(api.MapGroup("/organizations").WithTags("Organizations").RequireAuthorization());

        var tenant = api.MapGroup(TenantPrefix);
        MapOrganization(tenant.MapGroup(string.Empty).WithTags("Organizations"));
        MapMembers(tenant.MapGroup("/members").WithTags("Members"));
        MapInvitations(tenant.MapGroup("/invitations").WithTags("Invitations"));

        MapPreview(api);

        // Not a tenant route: the invitee is not a member yet.
        api.MapPost("/invitations/accept", async (TokenRequest request, AcceptInvitation useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(request.Token, ct)))
            .RequireAuthorization()
            .WithTags("Invitations")
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("Accept an invitation. The signed-in email address must be the invited one.")
            .Produces<OrganizationDto>()
            .WithProblems(400, 401, 404, 409);
    }

    private static void MapPreview(RouteGroupBuilder api) =>
        api.MapPost("/invitations/preview", async (TokenRequest request, PreviewInvitation useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(request.Token, ct)))
            .AddEndpointFilter<NoStoreFilter>()
            .WithTags("Invitations")
            .RateLimited(RateLimitPolicies.Auth)
            .WithSummary("What an invitation is about. Anonymous: possession of the token is the authorization.")
            .Produces<InvitationPreviewDto>()
            .WithProblems(400, 404);

    private static void MapOwn(RouteGroupBuilder group)
    {
        group.MapPost("/", async (CreateOrganizationRequest request, CreateOrganization useCase, CancellationToken ct) =>
            {
                var organization = await useCase.ExecuteAsync(request.Name, request.Slug, ct);
                return Results.Created($"/api/v1/organizations/{organization.Id}", organization);
            })
            .WithSummary("Create an organization. The caller becomes Owner, the plan is Free.")
            .Produces<OrganizationDto>(StatusCodes.Status201Created)
            .WithProblems(400, 401, 409);

        group.MapGet("/", async (int? page, int? pageSize, ListOwnOrganizations useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(PageRequest.Create(page, pageSize), ct)))
            .WithSummary("The organizations of the signed-in user, by name.")
            .Produces<PagedResult<OrganizationSummaryDto>>()
            .WithProblems(400, 401);
    }

    private static void MapOrganization(RouteGroupBuilder group)
    {
        group.MapGet("/", async (Guid orgId, GetOrganization useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(ct)))
            .RequireOrganization(OrganizationAction.Read)
            .WithSummary("One organization with the caller's role and the plan limits.")
            .Produces<OrganizationDto>()
            .WithProblems(401, 404);

        group.MapPatch("/", async (Guid orgId, UpdateOrganizationRequest request, UpdateOrganization useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(request.Name, request.Slug, ct)))
            .RequireOrganization(OrganizationAction.UpdateOrganization)
            .WithSummary("Change name or slug (Owner).")
            .Produces<OrganizationDto>()
            .WithProblems(400, 401, 403, 404, 409);

        group.MapDelete("/", async (Guid orgId, DeleteOrganization useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.DeleteOrganization)
            .WithSummary("Delete the organization and everything in it (Owner).")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404);

        group.MapPost("/transfer-ownership", async (
                Guid orgId, TransferOwnershipRequest request, TransferOwnership useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(request.UserId, ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.TransferOwnership)
            .WithSummary("Make another member Owner; the caller becomes Admin (Owner).")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(400, 401, 403, 404);
    }

    private static void MapMembers(RouteGroupBuilder group)
    {
        group.MapGet("/", async (Guid orgId, int? page, int? pageSize, ListMembers useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(PageRequest.Create(page, pageSize), ct)))
            .RequireOrganization(OrganizationAction.Read)
            .WithSummary("Members, in the order they joined.")
            .Produces<PagedResult<MemberDto>>()
            .WithProblems(400, 401, 404);

        group.MapPatch("/{userId:guid}", async (
                Guid orgId, Guid userId, ChangeRoleRequest request, ChangeMemberRole useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(userId, request.Role, ct)))
            .RequireOrganization(OrganizationAction.ChangeRole)
            .WithSummary("Change the role of a member (Owner).")
            .Produces<MemberDto>()
            .WithProblems(400, 401, 403, 404, 409);

        group.MapDelete("/me", async (Guid orgId, LeaveOrganization useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.Leave)
            .WithSummary("Leave the organization (every role; not the last Owner).")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 404, 409);

        group.MapDelete("/{userId:guid}", async (
                Guid orgId,
                Guid userId,
                ClaimsPrincipal principal,
                IAuthorizationService authorization,
                GetMember getMember,
                RemoveMember useCase,
                CancellationToken ct) =>
            {
                var member = await getMember.ExecuteAsync(userId, ct);
                if (!(await authorization.AuthorizeAsync(principal, member, new RemoveMemberRequirement())).Succeeded)
                {
                    throw DomainException.Forbidden();
                }

                await useCase.ExecuteAsync(userId, ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.RemoveMember)
            .WithSummary("Remove a member (Owner: anyone, Admin: Members and Viewers).")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404, 409);
    }

    private static void MapInvitations(RouteGroupBuilder group)
    {
        group.MapGet("/", async (Guid orgId, int? page, int? pageSize, ListInvitations useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(PageRequest.Create(page, pageSize), ct)))
            .RequireOrganization(OrganizationAction.ViewInvitations)
            .WithSummary("Open invitations, newest first (Owner, Admin).")
            .Produces<PagedResult<InvitationDto>>()
            .WithProblems(400, 401, 403, 404);

        group.MapPost("/", async (Guid orgId, InviteRequest request, InviteMember useCase, CancellationToken ct) =>
            {
                var invitation = await useCase.ExecuteAsync(request.Email, request.Role, ct);
                return Results.Created((string?)null, invitation);
            })
            .RequireOrganization(OrganizationAction.Invite)
            .WithSummary("Invite by email (Owner: Admin, Member, Viewer; Admin: Member, Viewer).")
            .Produces<InvitationDto>(StatusCodes.Status201Created)
            .WithProblems(400, 401, 403, 404, 409);

        group.MapDelete("/{invitationId:guid}", async (
                Guid orgId, Guid invitationId, RevokeInvitation useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(invitationId, ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.RevokeInvitation)
            .WithSummary("Revoke an open invitation (Owner, Admin).")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404, 409);
    }
}
