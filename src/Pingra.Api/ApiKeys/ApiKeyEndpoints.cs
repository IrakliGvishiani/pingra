using Pingra.Api.Diagnostics;
using Pingra.Api.Organizations;
using Pingra.Application.ApiKeys;
using Pingra.Domain.Organizations;

namespace Pingra.Api.ApiKeys;

/// <summary>Managing keys is for people only: none of these endpoints accepts a key (ADR 0018).</summary>
public static class ApiKeyEndpoints
{
    public static void MapApiKeyEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup(OrganizationEndpoints.TenantPrefix + "/api-keys").WithTags("API keys");

        group.MapGet("/", async (Guid orgId, ListApiKeys useCase, CancellationToken ct) => Results.Ok(await useCase.ExecuteAsync(ct)))
            .RequireOrganization(OrganizationAction.ManageApiKeys)
            .WithSummary("The API keys of the organization, newest first, revoked ones included (Owner, Admin). Never the key itself.")
            .Produces<IReadOnlyList<ApiKeyDto>>()
            .WithProblems(401, 403, 404);

        group.MapPost("/", async (Guid orgId, CreateApiKeyInput input, CreateApiKey useCase, CancellationToken ct) =>
            {
                var created = await useCase.ExecuteAsync(input, ct);
                return Results.Created($"/api/v1/organizations/{orgId}/api-keys/{created.ApiKey.Id}", created);
            })
            .RequireOrganization(OrganizationAction.ManageApiKeys)
            .WithSummary("Create a key (Owner, Admin). The answer is the only time the whole key is shown. 403 plan_limit_reached.")
            .Produces<CreatedApiKeyDto>(StatusCodes.Status201Created)
            .WithProblems(400, 401, 403, 404);

        group.MapDelete("/{keyId:guid}", async (Guid orgId, Guid keyId, RevokeApiKey useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(keyId, ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.ManageApiKeys)
            .WithSummary("Revoke a key (Owner, Admin). Effective with the next request; revoking again changes nothing.")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404);
    }
}
