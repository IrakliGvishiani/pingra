using Pingra.Api.Auth;
using Pingra.Domain.ApiKeys;
using Pingra.Api.Diagnostics;
using Pingra.Api.Organizations;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Application.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Api.Monitors;

public static class MonitorEndpoints
{
    public static void MapMonitorEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup(OrganizationEndpoints.TenantPrefix + "/monitors").WithTags("Monitors");

        group.MapGet("/", async (
                Guid orgId,
                int? page,
                int? pageSize,
                string? state,
                bool? isPaused,
                string? search,
                ListMonitors useCase,
                CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(state, isPaused, search, PageRequest.Create(page, pageSize), ct)))
            .RequireOrganization(OrganizationAction.Read)
            .AcceptApiKey(ApiKeyScope.MonitorsRead)
            .WithSummary("Monitors by name. Filters: state (Unknown, Up, Down), isPaused, search in name and URL. With counts and the plan limit.")
            .Produces<MonitorListDto>()
            .WithProblems(400, 401, 404);

        group.MapPost("/", async (Guid orgId, CreateMonitorInput input, CreateMonitor useCase, CancellationToken ct) =>
            {
                var monitor = await useCase.ExecuteAsync(input, ct);
                return Results.Created($"/api/v1/organizations/{orgId}/monitors/{monitor.Id}", monitor);
            })
            .RequireOrganization(OrganizationAction.ManageMonitors)
            .AcceptApiKey(ApiKeyScope.MonitorsWrite)
            .WithSummary("Create a monitor (Owner, Admin, Member). 403 plan_limit_reached carries limit and usage.")
            .Produces<MonitorDto>(StatusCodes.Status201Created)
            .WithProblems(400, 401, 403, 404);

        group.MapGet("/{monitorId:guid}", async (Guid orgId, Guid monitorId, GetMonitor useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(monitorId, ct)))
            .RequireOrganization(OrganizationAction.Read)
            .AcceptApiKey(ApiKeyScope.MonitorsRead)
            .WithSummary("One monitor. The values of secret headers are never returned.")
            .Produces<MonitorDto>()
            .WithProblems(401, 404);

        group.MapPatch("/{monitorId:guid}", async (
                Guid orgId, Guid monitorId, UpdateMonitorInput input, UpdateMonitor useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(monitorId, input, ct)))
            .RequireOrganization(OrganizationAction.ManageMonitors)
            .AcceptApiKey(ApiKeyScope.MonitorsWrite)
            .WithSummary("Change a monitor (Owner, Admin, Member). Properties that are not sent stay unchanged.")
            .Produces<MonitorDto>()
            .WithProblems(400, 401, 403, 404);

        group.MapDelete("/{monitorId:guid}", async (Guid orgId, Guid monitorId, DeleteMonitor useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(monitorId, ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.ManageMonitors)
            .AcceptApiKey(ApiKeyScope.MonitorsWrite)
            .WithSummary("Delete a monitor (Owner, Admin, Member).")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404);

        group.MapPost("/{monitorId:guid}/pause", async (Guid orgId, Guid monitorId, PauseMonitor useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(monitorId, ct)))
            .RequireOrganization(OrganizationAction.ManageMonitors)
            .AcceptApiKey(ApiKeyScope.MonitorsWrite)
            .WithSummary("Pause a monitor (Owner, Admin, Member). Idempotent.")
            .Produces<MonitorDto>()
            .WithProblems(401, 403, 404);

        group.MapPost("/{monitorId:guid}/resume", async (Guid orgId, Guid monitorId, ResumeMonitor useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(monitorId, ct)))
            .RequireOrganization(OrganizationAction.ManageMonitors)
            .AcceptApiKey(ApiKeyScope.MonitorsWrite)
            .WithSummary("Resume a monitor (Owner, Admin, Member). Idempotent.")
            .Produces<MonitorDto>()
            .WithProblems(401, 403, 404);

        group.MapPost("/{monitorId:guid}/check-now", async (Guid orgId, Guid monitorId, RequestCheck useCase, CancellationToken ct) =>
                Results.Accepted(value: await useCase.ExecuteAsync(monitorId, ct)))
            .RequireOrganization(OrganizationAction.ManageMonitors)
            .AcceptApiKey(ApiKeyScope.MonitorsWrite)
            .WithSummary("Check a monitor as soon as possible (Owner, Admin, Member). 409 check_now_too_soon within 10 seconds, monitor_paused.")
            .Produces<MonitorDto>(StatusCodes.Status202Accepted)
            .WithProblems(401, 403, 404, 409);

        group.MapGet("/{monitorId:guid}/results", async (
                Guid orgId,
                Guid monitorId,
                DateTimeOffset? from,
                DateTimeOffset? to,
                int? page,
                int? pageSize,
                ListCheckResults useCase,
                CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(monitorId, from, to, PageRequest.Create(page, pageSize), ct)))
            .RequireOrganization(OrganizationAction.Read)
            .AcceptApiKey(ApiKeyScope.ResultsRead)
            .WithSummary("Results of a monitor, the newest first. From is included, to is not.")
            .Produces<PagedResult<CheckResultDto>>()
            .WithProblems(400, 401, 404);

        group.MapGet("/{monitorId:guid}/stats", async (
                Guid orgId, Guid monitorId, string? range, GetMonitorStats useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(monitorId, range, ct)))
            .RequireOrganization(OrganizationAction.Read)
            .AcceptApiKey(ApiKeyScope.ResultsRead)
            .WithSummary("Uptime and response times of the last 1h or 24h (default). Other ranges: 400 range_not_supported_yet.")
            .Produces<MonitorStatsDto>()
            .WithProblems(400, 401, 404);
    }
}
