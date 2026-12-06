using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Pingra.Api.Auth;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;

namespace Pingra.Api.Organizations;

/// <summary>The caller must be a member of the organization in the route and the role must allow the action.</summary>
public sealed class OrganizationRequirement(OrganizationAction action) : IAuthorizationRequirement
{
    public OrganizationAction Action { get; } = action;
}

/// <summary>
/// Resolves the tenant: verifies membership, then selects the tenant for this request. Everything behind it only
/// sees data of that organization.
/// </summary>
internal sealed class OrganizationAuthorizationHandler(
    IMembershipResolver memberships, ICurrentUser user, ICurrentApiKey apiKey, ICurrentTenant tenant)
    : AuthorizationHandler<OrganizationRequirement>
{
    public const string RouteParameter = "orgId";

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, OrganizationRequirement requirement)
    {
        if (apiKey.Caller is { } key)
        {
            AuthorizeApiKey(context, requirement, key);
            return;
        }

        if (context.Resource is not HttpContext http || user.Id is not { } userId)
        {
            return;
        }

        // Until a tenant is entered, the query filter shows only the caller's own memberships.
        var role = Guid.TryParse(http.GetRouteValue(RouteParameter)?.ToString(), out var organizationId)
            ? await memberships.FindOwnRoleAsync(organizationId, userId, http.RequestAborted)
            : null;
        if (role is null)
        {
            context.Fail(new NotAMemberReason(this));
            return;
        }

        tenant.Enter(organizationId, role.Value);
        if (OrganizationPermissions.Can(role.Value, requirement.Action))
        {
            context.Succeed(requirement);
        }
    }

    /// <summary>
    /// A key acts only in its own organization (its tenant was selected when it was verified), only on endpoints that accept keys,
    /// and only with the scope the endpoint names. A key of another organization gets the same 404 as a non-member.
    /// </summary>
    private void AuthorizeApiKey(AuthorizationHandlerContext context, OrganizationRequirement requirement, ApiKeyCaller key)
    {
        if (context.Resource is not HttpContext http
            || !Guid.TryParse(http.GetRouteValue(RouteParameter)?.ToString(), out var organizationId)
            || organizationId != key.OrganizationId)
        {
            context.Fail(new NotAMemberReason(this));
            return;
        }

        var access = http.GetEndpoint()?.Metadata.GetMetadata<ApiKeyAccess>();
        if (access is null || !key.Allows(access.Scope)
            || (requirement.Action != OrganizationAction.Read && !key.CanPerform(requirement.Action)))
        {
            context.Fail(new InsufficientScopeReason(this));
            return;
        }

        context.Succeed(requirement);
    }
}

internal sealed class InsufficientScopeReason(IAuthorizationHandler handler)
    : AuthorizationFailureReason(handler, "The API key does not have the scope this endpoint needs.");

internal sealed class NotAMemberReason(IAuthorizationHandler handler)
    : AuthorizationFailureReason(handler, "Not a member of the organization.");

/// <summary>Resource-based: whether the caller may remove this particular member.</summary>
public sealed class RemoveMemberRequirement : IAuthorizationRequirement;

internal sealed class RemoveMemberHandler(ICurrentTenant tenant) : AuthorizationHandler<RemoveMemberRequirement, MemberDto>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, RemoveMemberRequirement requirement, MemberDto resource)
    {
        if (tenant.Role is { } role && OrganizationPermissions.CanRemove(role, Enum.Parse<OrganizationRole>(resource.Role)))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Answers 404 instead of 403 to non-members, so the existence of an organization is not revealed.</summary>
internal sealed class HideForeignOrganizations : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(
        RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailureReasons.Any(r => r is NotAMemberReason) == true)
        {
            // The status code pages middleware turns this into the same problem as an unknown route.
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailureReasons.Any(r => r is InsufficientScopeReason) == true)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails =
                {
                    Status = StatusCodes.Status403Forbidden,
                    Title = "The API key does not have the scope this endpoint needs.",
                    Extensions = { ["code"] = Domain.Common.ErrorCodes.InsufficientScope },
                },
            }).AsTask();
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }
}

public static class OrganizationAuthorizationSetup
{
    public static IServiceCollection AddOrganizationAuthorization(this IServiceCollection services)
    {
        var authorization = services.AddAuthorizationBuilder();
        foreach (var action in Enum.GetValues<OrganizationAction>())
        {
            authorization.AddPolicy(PolicyName(action), policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new OrganizationRequirement(action)));
        }

        services.AddScoped<IAuthorizationHandler, OrganizationAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, RemoveMemberHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, HideForeignOrganizations>();
        return services;
    }

    public static TBuilder RequireOrganization<TBuilder>(this TBuilder builder, OrganizationAction action)
        where TBuilder : IEndpointConventionBuilder => builder.RequireAuthorization(PolicyName(action));

    private static string PolicyName(OrganizationAction action) => $"Organization.{action}";
}
