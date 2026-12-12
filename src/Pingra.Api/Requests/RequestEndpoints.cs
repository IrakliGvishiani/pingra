using Microsoft.AspNetCore.Mvc;
using Pingra.Api.Diagnostics;
using Pingra.Api.Organizations;
using Pingra.Application.Common;
using Pingra.Application.Requests;
using Pingra.Domain.Organizations;

namespace Pingra.Api.Requests;

/// <summary>
/// The request runner (ADR 0023, docs/request-runner.md): members and above, never an API key (no AcceptApiKey, so a key is refused
/// with 401 api_key_not_accepted before anything is looked up).
/// </summary>
public static class RequestEndpoints
{
    /// <summary>The JSON of a run: the body limit of the runner (at most 1 MB) with room for headers and escaping.</summary>
    public const long MaxRunRequestBytes = 3 * 1024 * 1024;

    public static void MapRequestEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup(OrganizationEndpoints.TenantPrefix + "/requests").WithTags("Request runner")
            .RequireOrganization(OrganizationAction.RunRequests);

        group.MapPost("/run", async (Guid orgId, RunRequestInput input, RunHttpRequest useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(input, ct)))
            .WithMetadata(new RequestSizeLimitAttribute(MaxRunRequestBytes))
            .WithSummary("Send one request from the server through the SSRF guard (Owner, Admin, Member). Failures of the target are a result with error.code; 429 rate_limited per member and organization.")
            .Produces<RunResponseDto>()
            .WithProblems(400, 401, 403, 404, 413, 429);

        group.MapGet("/history", async (Guid orgId, int? page, int? pageSize, ListRequestRuns useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(PageRequest.Create(page, pageSize), ct)))
            .WithSummary("The runs of the organization, the newest first. Secret values were never stored.")
            .Produces<PagedResult<RequestRunListItemDto>>()
            .WithProblems(400, 401, 403, 404);

        group.MapGet("/history/{runId:guid}", async (Guid orgId, Guid runId, GetRequestRun useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(runId, ct)))
            .WithSummary("One run of the history, to load it again. Secret headers have no value.")
            .Produces<RequestRunDto>()
            .WithProblems(401, 403, 404);

        group.MapDelete("/history/{runId:guid}", async (Guid orgId, Guid runId, DeleteRequestRun useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(runId, ct);
                return Results.NoContent();
            })
            .WithSummary("Delete one run of the history.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404);

        group.MapDelete("/history", async (Guid orgId, ClearRequestRuns useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(ct);
                return Results.NoContent();
            })
            .WithSummary("Delete the whole history of the organization.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404);

        group.MapPost("/monitor", async (Guid orgId, CreateMonitorFromRequestInput input, CreateMonitorFromRequest useCase, CancellationToken ct) =>
            {
                var created = await useCase.ExecuteAsync(input, ct);
                return Results.Created($"/api/v1/organizations/{orgId}/monitors/{created.Monitor.Id}", created);
            })
            .WithSummary("Create a monitor from a run of the history (historyId) or a request definition (request), with the rules of monitors. notConverted names what the monitor did not get.")
            .Produces<MonitorFromRequestDto>(StatusCodes.Status201Created)
            .WithProblems(400, 401, 403, 404);
    }
}
