using Pingra.Api.Diagnostics;
using Pingra.Api.Organizations;
using Pingra.Application.Alerts;
using Pingra.Application.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Api.Alerts;

/// <summary>The channels that a monitor selected, for channels with the scope Selected.</summary>
public sealed record MonitorChannelsDto(IReadOnlyList<Guid>? ChannelIds);

public static class ChannelEndpoints
{
    public static void MapChannelEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup(OrganizationEndpoints.TenantPrefix + "/channels").WithTags("Alert channels");

        group.MapGet("/", async (Guid orgId, int? page, int? pageSize, ListChannels useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(PageRequest.Create(page, pageSize), ct)))
            .RequireOrganization(OrganizationAction.Read)
            .WithSummary("Alert channels by name. URLs are masked for everybody, email addresses for Members and Viewers.")
            .Produces<PagedResult<ChannelDto>>()
            .WithProblems(400, 401, 404);

        group.MapPost("/", async (Guid orgId, CreateChannelInput input, CreateChannel useCase, HttpResponse response, CancellationToken ct) =>
            {
                var created = await useCase.ExecuteAsync(input, ct);
                DoNotStore(response);
                return Results.Created($"/api/v1/organizations/{orgId}/channels/{created.Channel.Id}", created);
            })
            .RequireOrganization(OrganizationAction.ManageChannels)
            .WithSummary("Create a channel (Owner, Admin). The answer contains the signing secret of a webhook, the only time. 403 plan_limit_reached.")
            .Produces<ChannelSecretDto>(StatusCodes.Status201Created)
            .WithProblems(400, 401, 403, 404);

        group.MapGet("/{channelId:guid}", async (Guid orgId, Guid channelId, GetChannel useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(channelId, ct)))
            .RequireOrganization(OrganizationAction.Read)
            .WithSummary("One channel, with the newest test message.")
            .Produces<ChannelDto>()
            .WithProblems(401, 404);

        group.MapPatch("/{channelId:guid}", async (
                Guid orgId, Guid channelId, UpdateChannelInput input, UpdateChannel useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(channelId, input, ct)))
            .RequireOrganization(OrganizationAction.ManageChannels)
            .WithSummary("Change a channel (Owner, Admin). Properties that are not sent, and an empty target, stay unchanged.")
            .Produces<ChannelDto>()
            .WithProblems(400, 401, 403, 404);

        group.MapDelete("/{channelId:guid}", async (Guid orgId, Guid channelId, DeleteChannel useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(channelId, ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.ManageChannels)
            .WithSummary("Delete a channel (Owner, Admin). Messages that are waiting are not sent.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404);

        group.MapPost("/{channelId:guid}/test", async (Guid orgId, Guid channelId, TestChannel useCase, CancellationToken ct) =>
                Results.Accepted(value: await useCase.ExecuteAsync(channelId, ct)))
            .RequireOrganization(OrganizationAction.ManageChannels)
            .WithSummary("Queue a test message (Owner, Admin). 409 test_too_soon within 10 seconds, channel_disabled.")
            .Produces<ChannelTestDto>(StatusCodes.Status202Accepted)
            .WithProblems(401, 403, 404, 409);

        group.MapPost("/{channelId:guid}/rotate-secret", async (
                Guid orgId, Guid channelId, RotateWebhookSecret useCase, HttpResponse response, CancellationToken ct) =>
            {
                var rotated = await useCase.ExecuteAsync(channelId, ct);
                DoNotStore(response);
                return Results.Ok(rotated);
            })
            .RequireOrganization(OrganizationAction.ManageChannels)
            .WithSummary("A new signing secret (Owner, Admin). The old one stops at once, and this answer is the only one with the new one. 409 channel_has_no_secret.")
            .Produces<ChannelSecretDto>()
            .WithProblems(401, 403, 404, 409);

        var selection = api.MapGroup(OrganizationEndpoints.TenantPrefix + "/monitors/{monitorId:guid}/channels").WithTags("Alert channels");

        selection.MapGet("/", async (Guid orgId, Guid monitorId, GetMonitorChannels useCase, CancellationToken ct) =>
                Results.Ok(new MonitorChannelsDto(await useCase.ExecuteAsync(monitorId, ct))))
            .RequireOrganization(OrganizationAction.Read)
            .WithSummary("The channels a monitor selected. Channels for all monitors are told anyway.")
            .Produces<MonitorChannelsDto>()
            .WithProblems(401, 404);

        selection.MapPut("/", async (Guid orgId, Guid monitorId, MonitorChannelsDto input, SetMonitorChannels useCase, CancellationToken ct) =>
                Results.Ok(new MonitorChannelsDto(await useCase.ExecuteAsync(monitorId, input.ChannelIds, ct))))
            .RequireOrganization(OrganizationAction.ManageMonitors)
            .WithSummary("Replace the channels a monitor selected (Owner, Admin, Member).")
            .Produces<MonitorChannelsDto>()
            .WithProblems(400, 401, 403, 404);
    }

    /// <summary>The answer contains a secret.</summary>
    private static void DoNotStore(HttpResponse response) => response.Headers.CacheControl = "no-store";
}
