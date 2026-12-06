using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Pingra.Application.ApiKeys;
using Pingra.Application.Common;
using Pingra.Domain.ApiKeys;
using Pingra.Domain.Common;

namespace Pingra.Api.Auth;

/// <summary>
/// Endpoint metadata: this endpoint accepts API keys that have <see cref="Scope"/>. Endpoints without it never accept a key;
/// the list of endpoints that have it is pinned by an architecture test and documented in docs/role-matrix.md.
/// </summary>
public sealed class ApiKeyAccess(ApiKeyScope scope)
{
    public ApiKeyScope Scope { get; } = scope;
}

public static class ApiKeyAccessExtensions
{
    public static TBuilder AcceptApiKey<TBuilder>(this TBuilder builder, ApiKeyScope scope)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new ApiKeyAccess(scope));
}

/// <summary>
/// <c>Authorization: Bearer pgr_…</c> or <c>X-Api-Key: pgr_…</c>. Runs only on endpoints that accept keys: anywhere else a
/// presented key is refused before the database is asked. The key is never logged (ADR 0018).
/// </summary>
internal sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AuthenticateApiKey authenticate, ApiKeyMetrics metrics)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string HeaderName = "X-Api-Key";

    private const string FailureItem = "pingra.api-key-failure";

    /// <summary>The presented key, or null when the request carries none (then the JWT scheme handles it).</summary>
    public static string? Presented(HttpRequest request)
    {
        if (request.Headers.TryGetValue(HeaderName, out var header))
        {
            return header.Count == 1 ? header[0] ?? string.Empty : string.Empty;
        }

        var authorization = request.Headers.Authorization.ToString();
        const string Bearer = "Bearer ";
        return authorization.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase)
            && authorization.AsSpan(Bearer.Length).TrimStart().StartsWith(ApiKeyToken.Scheme, StringComparison.Ordinal)
                ? authorization[Bearer.Length..].Trim()
                : null;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Presented(Request) is not { } presented)
        {
            return AuthenticateResult.NoResult();
        }

        if (Context.GetEndpoint()?.Metadata.GetMetadata<ApiKeyAccess>() is null)
        {
            Context.Items[FailureItem] = ErrorCodes.ApiKeyNotAccepted;
            metrics.Authenticated("not_accepted");
            return AuthenticateResult.Fail("API keys are not accepted by this endpoint.");
        }

        if (await authenticate.ExecuteAsync(presented, Context.RequestAborted) is not { } caller)
        {
            Context.Items[FailureItem] = ErrorCodes.InvalidApiKey;
            metrics.Authenticated("invalid");
            return AuthenticateResult.Fail("The API key is not valid.");
        }

        metrics.Authenticated("success");
        var identity = new ClaimsIdentity(
            [
                new Claim(ApiKeyClaims.KeyId, caller.Id.ToString()),
                new Claim(ApiKeyClaims.OrganizationId, caller.OrganizationId.ToString()),
                new Claim(ApiKeyClaims.RequestsPerMinute, caller.OrganizationRequestsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                .. caller.Scopes.Select(s => new Claim(ApiKeyClaims.Scope, s.ToString())),
            ],
            SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var code = Context.Items[FailureItem] as string ?? ErrorCodes.InvalidApiKey;
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        await Context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = Context,
            ProblemDetails =
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = code == ErrorCodes.ApiKeyNotAccepted
                    ? "This endpoint does not accept API keys."
                    : "The API key is missing, unknown, revoked or expired.",
                Extensions = { ["code"] = code },
            },
        });
    }
}

internal static class ApiKeyClaims
{
    public const string KeyId = "pingra_api_key";
    public const string OrganizationId = "pingra_org";
    public const string Scope = "pingra_scope";
    public const string RequestsPerMinute = "pingra_org_rpm";
}

internal sealed class HttpCurrentApiKey(IHttpContextAccessor accessor) : ICurrentApiKey
{
    public ApiKeyCaller? Caller
    {
        get
        {
            var user = accessor.HttpContext?.User;
            if (user?.Identity is not { IsAuthenticated: true, AuthenticationType: ApiKeyAuthenticationHandler.SchemeName }
                || !Guid.TryParse(user.FindFirst(ApiKeyClaims.KeyId)?.Value, out var id)
                || !Guid.TryParse(user.FindFirst(ApiKeyClaims.OrganizationId)?.Value, out var organizationId)
                || !int.TryParse(user.FindFirst(ApiKeyClaims.RequestsPerMinute)?.Value, System.Globalization.CultureInfo.InvariantCulture, out var perMinute))
            {
                return null;
            }

            return new ApiKeyCaller(
                id, organizationId, [.. user.FindAll(ApiKeyClaims.Scope).Select(c => Enum.Parse<ApiKeyScope>(c.Value))], perMinute);
        }
    }
}
