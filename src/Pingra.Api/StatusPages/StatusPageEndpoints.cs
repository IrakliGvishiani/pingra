using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Pingra.Api.Diagnostics;
using Pingra.Api.Organizations;
using Pingra.Application.StatusPages;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Api.StatusPages;

public static class StatusPageEndpoints
{
    public const string RateLimitPolicy = "public-status";

    public static void MapStatusPageEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup(OrganizationEndpoints.TenantPrefix + "/status-pages").WithTags("Status pages");

        group.MapGet("/", async (Guid orgId, ListStatusPages useCase, CancellationToken ct) => Results.Ok(await useCase.ExecuteAsync(ct)))
            .RequireOrganization(OrganizationAction.Read)
            .WithSummary("The status pages of the organization, oldest first.")
            .Produces<IReadOnlyList<StatusPageListItemDto>>()
            .WithProblems(401, 404);

        group.MapPost("/", async (Guid orgId, StatusPageInput input, CreateStatusPage useCase, CancellationToken ct) =>
            {
                var created = await useCase.ExecuteAsync(input, ct);
                return Results.Created($"/api/v1/organizations/{orgId}/status-pages/{created.Id}", created);
            })
            .RequireOrganization(OrganizationAction.ManageStatusPages)
            .WithSummary("Create an unpublished status page (Owner, Admin). 403 plan_limit_reached, 409 slug_taken.")
            .Produces<StatusPageDto>(StatusCodes.Status201Created)
            .WithProblems(400, 401, 403, 404, 409);

        group.MapGet("/{pageId:guid}", async (Guid orgId, Guid pageId, GetStatusPage useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(pageId, ct)))
            .RequireOrganization(OrganizationAction.Read)
            .WithSummary("One status page with its monitors, their public and their real names.")
            .Produces<StatusPageDto>()
            .WithProblems(401, 404);

        group.MapPut("/{pageId:guid}", async (Guid orgId, Guid pageId, StatusPageInput input, UpdateStatusPage useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(pageId, input, ct)))
            .RequireOrganization(OrganizationAction.ManageStatusPages)
            .WithSummary("Replace slug, title, description, noIndex and the shown monitors (Owner, Admin). Visible at once on the public page.")
            .Produces<StatusPageDto>()
            .WithProblems(400, 401, 403, 404, 409);

        group.MapPost("/{pageId:guid}/publish", async (Guid orgId, Guid pageId, PublishStatusPage useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(pageId, ct)))
            .RequireOrganization(OrganizationAction.ManageStatusPages)
            .WithSummary("Make the page public (Owner, Admin). 409 status_page_empty without monitors.")
            .Produces<StatusPageDto>()
            .WithProblems(401, 403, 404, 409);

        group.MapPost("/{pageId:guid}/unpublish", async (Guid orgId, Guid pageId, UnpublishStatusPage useCase, CancellationToken ct) =>
                Results.Ok(await useCase.ExecuteAsync(pageId, ct)))
            .RequireOrganization(OrganizationAction.ManageStatusPages)
            .WithSummary("Take the page down at once (Owner, Admin).")
            .Produces<StatusPageDto>()
            .WithProblems(401, 403, 404);

        group.MapDelete("/{pageId:guid}", async (Guid orgId, Guid pageId, DeleteStatusPage useCase, CancellationToken ct) =>
            {
                await useCase.ExecuteAsync(pageId, ct);
                return Results.NoContent();
            })
            .RequireOrganization(OrganizationAction.ManageStatusPages)
            .WithSummary("Delete a status page (Owner, Admin).")
            .Produces(StatusCodes.Status204NoContent)
            .WithProblems(401, 403, 404);

        api.MapGet("/public/status/{slug}", ReadPublicAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy)
            .WithTags("Public status pages")
            .WithSummary("A published status page, for anyone. Unknown and unpublished slugs are the same 404. Cached briefly, with an ETag.")
            .Produces<PublicStatusPageDto>()
            .Produces(StatusCodes.Status304NotModified)
            .WithProblems(404, 429);
    }

    /// <summary>Per client address, a fixed window of one minute (ADR 0016).</summary>
    public static IServiceCollection AddPublicStatusRateLimit(this IServiceCollection services) => services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy(RateLimitPolicy, context =>
        {
            var perMinute = context.RequestServices.GetRequiredService<IOptions<PublicStatusOptions>>().Value.RequestsPerMinute;
            return RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        });
        options.OnRejected = async (context, ct) =>
        {
            var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1);
            context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context.HttpContext,
                ProblemDetails = { Status = StatusCodes.Status429TooManyRequests, Title = "Too many requests.", Detail = "Try again later." },
            });
        };
    });

    private static async Task<IResult> ReadPublicAsync(
        string slug, GetPublicStatusPage useCase, HttpContext context, IOptions<JsonOptions> json, IOptions<PublicStatusOptions> options, CancellationToken ct)
    {
        var page = await useCase.ExecuteAsync(slug, ct);
        var body = JsonSerializer.SerializeToUtf8Bytes(page, json.Value.SerializerOptions);
        var etag = new EntityTagHeaderValue($"\"{Convert.ToBase64String(SHA256.HashData(body), 0, 16).TrimEnd('=').Replace('+', '-').Replace('/', '_')}\"");
        var response = context.Response;
        response.Headers.CacheControl = $"public, max-age={options.Value.CacheSeconds}";
        response.Headers.ETag = etag.ToString();
        if (page.NoIndex)
        {
            response.Headers["X-Robots-Tag"] = "noindex";
        }

        var match = context.Request.GetTypedHeaders().IfNoneMatch;
        return match.Any(m => m.Compare(etag, useStrongComparison: false))
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : Results.Bytes(body, "application/json");
    }
}
