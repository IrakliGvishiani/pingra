using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.Extensions.Options;
using Pingra.Api.Auth;
using Pingra.Application.Common;
using Pingra.Infrastructure.RateLimiting;
using StackExchange.Redis;

namespace Pingra.Api.RateLimiting;

/// <summary>Limits per minute, as token buckets: a client may use the whole minute at once, then one request per 60/limit seconds.</summary>
public sealed class RateLimitingOptions
{
    public const string Section = "RateLimiting";

    /// <summary>Prefix of the Redis keys, so several deployments can share one Redis.</summary>
    [Required]
    public string KeyPrefix { get; set; } = "pingra:rl:";

    /// <summary>Per client address, for every endpoint that signs in, registers, refreshes or redeems a token, and for failed keys.</summary>
    [Range(1, RateLimitBucket.MaxCapacity)]
    public int AuthPerMinute { get; set; } = 20;

    /// <summary>Per client address, for public status pages.</summary>
    [Range(1, RateLimitBucket.MaxCapacity)]
    public int PublicStatusPerMinute { get; set; } = 120;

    /// <summary>Per API key. All keys of an organization also share the limit of its plan.</summary>
    [Range(1, RateLimitBucket.MaxCapacity)]
    public int ApiKeyPerMinute { get; set; } = 120;

    /// <summary>
    /// Per signed-in user, for every request without a policy of its own (ADR 0019). A visible monitor page sends about 28 a
    /// minute, so this leaves room for about 20 of them at once, and stops a runaway or stolen session.
    /// </summary>
    [Range(1, RateLimitBucket.MaxCapacity)]
    public int UserPerMinute { get; set; } = 600;
}

public static class RateLimitPolicies
{
    public const string Auth = "auth";
    public const string PublicStatus = "public-status";
    public const string ApiKey = "api-key";
    public const string User = "user";
}

/// <summary>Which buckets a request takes from. One class per kind of policy; the middleware picks one by name.</summary>
public interface IRateLimitPolicy
{
    string Name { get; }

    /// <summary>Null when the policy does not apply to this request.</summary>
    IReadOnlyList<RateLimitBucket>? BucketsFor(HttpContext context);
}

/// <summary>One bucket per client address and policy. The address is the one the server sees (forwarded headers: Part B).</summary>
internal sealed class ClientAddressPolicy(string name, Func<RateLimitingOptions, int> perMinute, IOptions<RateLimitingOptions> options)
    : IRateLimitPolicy
{
    public string Name => name;

    public IReadOnlyList<RateLimitBucket> BucketsFor(HttpContext context) =>
    [
        new($"{name}:ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}", perMinute(options.Value), TimeSpan.FromMinutes(1)),
    ];
}

/// <summary>A bucket per key and one per organization, sized by its plan. A request takes from both or from neither.</summary>
internal sealed class ApiKeyPolicy(ICurrentApiKey apiKey, IOptions<RateLimitingOptions> options) : IRateLimitPolicy
{
    public string Name => RateLimitPolicies.ApiKey;

    public IReadOnlyList<RateLimitBucket>? BucketsFor(HttpContext context) => apiKey.Caller is { } key
        ?
        [
            new($"key:{key.Id}", options.Value.ApiKeyPerMinute, TimeSpan.FromMinutes(1)),
            new($"org:{key.OrganizationId}", key.OrganizationRequestsPerMinute, TimeSpan.FromMinutes(1)),
        ]
        : null;
}

/// <summary>One bucket per signed-in user, wherever the requests come from.</summary>
internal sealed class SignedInUserPolicy(ICurrentUser user, IOptions<RateLimitingOptions> options) : IRateLimitPolicy
{
    public string Name => RateLimitPolicies.User;

    public IReadOnlyList<RateLimitBucket>? BucketsFor(HttpContext context) => user.Id is { } id
        ? [new($"user:{id}", options.Value.UserPerMinute, TimeSpan.FromMinutes(1))]
        : null;
}

/// <summary>Endpoint metadata: limit this endpoint per client address with the named policy.</summary>
public sealed class RateLimitedMetadata(string policy)
{
    public string Policy { get; } = policy;
}

public static class RateLimitingSetup
{
    public static TBuilder RateLimited<TBuilder>(this TBuilder builder, string policy)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new RateLimitedMetadata(policy));

    public static IServiceCollection AddPingraRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RateLimitingOptions>().Bind(configuration.GetSection(RateLimitingOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<RateLimitMetrics>();
        services.AddSingleton<InMemoryRateLimitStore>();
        services.AddSingleton<IRateLimitStore>(sp => new FailOpenRateLimitStore(
            new RedisRateLimitStore(sp.GetRequiredService<IConnectionMultiplexer>(), sp.GetRequiredService<IOptions<RateLimitingOptions>>().Value.KeyPrefix),
            sp.GetRequiredService<InMemoryRateLimitStore>(),
            sp.GetRequiredService<RateLimitMetrics>(),
            sp.GetRequiredService<ILogger<FailOpenRateLimitStore>>()));
        services.AddScoped<IRateLimitPolicy>(sp => new ClientAddressPolicy(
            RateLimitPolicies.Auth, o => o.AuthPerMinute, sp.GetRequiredService<IOptions<RateLimitingOptions>>()));
        services.AddScoped<IRateLimitPolicy>(sp => new ClientAddressPolicy(
            RateLimitPolicies.PublicStatus, o => o.PublicStatusPerMinute, sp.GetRequiredService<IOptions<RateLimitingOptions>>()));
        services.AddScoped<IRateLimitPolicy, ApiKeyPolicy>();
        services.AddScoped<IRateLimitPolicy, SignedInUserPolicy>();
        return services;
    }
}

/// <summary>
/// Runs after authentication. A verified key is limited per key and organization; a key that failed counts against the client
/// address like a failed sign-in; otherwise the endpoint's policy applies, and without one a signed-in user's. Every limited answer carries
/// X-RateLimit-Limit, -Remaining and -Reset (seconds until the bucket is full); a refusal is 429 with Retry-After (ADR 0019).
/// </summary>
internal sealed class RateLimitMiddleware(RequestDelegate next, IRateLimitStore store, RateLimitMetrics metrics, TimeProvider timeProvider)
{
    public async Task InvokeAsync(HttpContext context, IEnumerable<IRateLimitPolicy> policies, ICurrentApiKey apiKey)
    {
        var name = apiKey.Caller is not null ? RateLimitPolicies.ApiKey
            : ApiKeyAuthenticationHandler.Presented(context.Request) is not null ? RateLimitPolicies.Auth
            : context.GetEndpoint()?.Metadata.GetMetadata<RateLimitedMetadata>()?.Policy ?? RateLimitPolicies.User;
        var policy = name is null ? null : policies.Single(p => p.Name == name);
        if (policy?.BucketsFor(context) is not { } buckets)
        {
            await next(context);
            return;
        }

        var decision = await store.TakeAsync(buckets, timeProvider.GetUtcNow(), context.RequestAborted);

        // Set when the answer starts: the exception handler clears headers of error answers.
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["X-RateLimit-Limit"] = decision.Limit.ToString(CultureInfo.InvariantCulture);
            headers["X-RateLimit-Remaining"] = decision.Remaining.ToString(CultureInfo.InvariantCulture);
            headers["X-RateLimit-Reset"] = Seconds(decision.ResetAfter);
            if (!decision.Allowed)
            {
                headers.RetryAfter = Seconds(decision.RetryAfter);
            }

            return Task.CompletedTask;
        });

        if (decision.Allowed)
        {
            await next(context);
            return;
        }

        metrics.Rejected(policy.Name);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = StatusCodes.Status429TooManyRequests, Title = "Too many requests.", Detail = "Try again later." },
        });
    }

    /// <summary>Whole seconds, rounded up and at least one, so a client that waits this long is not refused again.</summary>
    private static string Seconds(TimeSpan time) =>
        Math.Max(1, (long)Math.Ceiling(time.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
}
