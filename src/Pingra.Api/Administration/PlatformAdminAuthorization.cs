using Microsoft.AspNetCore.Authorization;
using Pingra.Application.Administration;
using Pingra.Application.Common;

namespace Pingra.Api.Administration;

/// <summary>The caller is a platform admin now: by the flag in the database, not by the claim of the token alone.</summary>
public sealed class PlatformAdminRequirement : IAuthorizationRequirement;

/// <summary>
/// A token lives up to its lifetime after the flag was taken back, so for actions across tenants its <c>platform_admin</c> claim is
/// not trusted: the flag is read from the database on every request (docs/role-matrix.md). An API key never passes, whoever created
/// it. Anonymous callers are refused by the policy before this runs (401); everyone else gets 403.
/// </summary>
internal sealed class PlatformAdminHandler(IPlatformAdmins admins, ICurrentUser user, ICurrentApiKey apiKey)
    : AuthorizationHandler<PlatformAdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PlatformAdminRequirement requirement)
    {
        if (apiKey.Caller is not null || user.Id is not { } userId)
        {
            return;
        }

        var aborted = context.Resource is HttpContext http ? http.RequestAborted : CancellationToken.None;
        if (await admins.IsPlatformAdminAsync(userId, aborted))
        {
            context.Succeed(requirement);
        }
    }
}

public static class PlatformAdminAuthorization
{
    public const string Policy = "PlatformAdmin";

    public static IServiceCollection AddPlatformAdminAuthorization(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new PlatformAdminRequirement()));
        services.AddScoped<IAuthorizationHandler, PlatformAdminHandler>();
        return services;
    }
}
