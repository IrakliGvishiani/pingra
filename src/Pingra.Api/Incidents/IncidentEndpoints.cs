using Pingra.Api.Auth;
using Pingra.Domain.ApiKeys;
using Pingra.Api.Diagnostics;
using Pingra.Api.Organizations;
using Pingra.Application.Common;
using Pingra.Application.Incidents;
using Pingra.Domain.Organizations;

namespace Pingra.Api.Incidents;

public static class IncidentEndpoints
{
    public static void MapIncidentEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup(OrganizationEndpoints.TenantPrefix + "/incidents").WithTags("Incidents");

        group.MapGet("/", async (
                Guid orgId, int? page, int? pageSize, string? status, Guid? monitorId, ListIncidents useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(status, monitorId, PageRequest.Create(page, pageSize), ct)))
            .RequireOrganization(OrganizationAction.Read)
            .AcceptApiKey(ApiKeyScope.IncidentsRead)
            .WithSummary("Incidents, the newest first. Filters: status (Open, Resolved), monitorId.")
            .Produces<PagedResult<IncidentListItemDto>>()
            .WithProblems(400, 401, 404);

        group.MapGet("/{incidentId:guid}", async (Guid orgId, Guid incidentId, GetIncident useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(incidentId, ct)))
            .RequireOrganization(OrganizationAction.Read)
            .AcceptApiKey(ApiKeyScope.IncidentsRead)
            .WithSummary("One incident with its messages.")
            .Produces<IncidentDto>()
            .WithProblems(401, 404);
    }
}
