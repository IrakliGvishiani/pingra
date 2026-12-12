using Pingra.Api.Diagnostics;
using Pingra.Application.Administration;
using Pingra.Application.Common;

namespace Pingra.Api.Administration;

/// <summary>A null or missing plan is a validation error.</summary>
public sealed record ChangePlanRequest(string? Plan);

/// <summary>
/// Operating the platform (docs/plans.md). Every route needs the PlatformAdmin policy and none accepts an API key; an architecture
/// test pins both. There is deliberately no route that grants the flag (docs/operations.md).
/// </summary>
public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/admin").WithTags("Platform admin").RequireAuthorization(PlatformAdminAuthorization.Policy);

        group.MapGet("/organizations", async (int? page, int? pageSize, ListPlatformOrganizations useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(PageRequest.Create(page, pageSize), ct)))
            .WithSummary("Every organization, newest first, with its plan, first owner and number of monitors. Platform admins only.")
            .Produces<PagedResult<PlatformOrganizationDto>>()
            .WithProblems(400, 401, 403);

        group.MapGet("/plans", async (ListPlans useCase, CancellationToken ct) => Results.Ok(await useCase.ExecuteAsync(ct)))
            .WithSummary("The plans that can be assigned, with their limits. Platform admins only.")
            .Produces<IReadOnlyList<PlanLimitsDto>>()
            .WithProblems(401, 403);

        group.MapPatch(
                "/organizations/{organizationId:guid}/plan",
                async (Guid organizationId, ChangePlanRequest request, ChangeOrganizationPlan useCase, CancellationToken ct) =>
                    Results.Ok(await useCase.ExecuteAsync(organizationId, request.Plan, ct)))
            .WithSummary(
                "Assign a plan by name or id. Audited. A downgrade deletes nothing: creations above the new limits are refused, retention "
                + "and the request limit follow the new plan from the next request. Platform admins only.")
            .Produces<PlatformOrganizationDto>()
            .WithProblems(400, 401, 403, 404);
    }
}
