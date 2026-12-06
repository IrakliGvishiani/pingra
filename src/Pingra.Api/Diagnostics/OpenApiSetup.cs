using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Pingra.Api.Auth;
using Pingra.Api.RateLimiting;
using Pingra.Application.Common;
using Pingra.Domain.ApiKeys;

namespace Pingra.Api.Diagnostics;

/// <summary>
/// Two documents: "v1" with every endpoint (Development only, with Swagger UI), and "public-v1" with only the endpoints that
/// accept API keys, the contract for programs. The latter is committed as docs/openapi/public-v1.json and pinned by a test.
/// </summary>
public static class OpenApiSetup
{
    public const string PublicDocument = "public-v1";

    private const string Bearer = "Bearer";
    private const string ApiKey = "ApiKey";
    private const string ApiKeyHeader = "ApiKeyHeader";
    private const string ProblemJson = "application/problem+json";

    public static IServiceCollection AddPingraOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi(options => Configure(options, "Pingra API", withJwt: true));
        services.AddOpenApi(PublicDocument, options =>
        {
            options.ShouldInclude = description => description.ActionDescriptor.EndpointMetadata.OfType<ApiKeyAccess>().Any();
            Configure(options, "Pingra API for programs (API keys)", withJwt: false);
        });
        return services;
    }

    public static RouteHandlerBuilder WithProblems(this RouteHandlerBuilder builder, params int[] statusCodes)
    {
        foreach (var status in statusCodes)
        {
            builder.Produces<ProblemDetails>(status, ProblemJson);
        }

        return builder;
    }

    private static void Configure(OpenApiOptions options, string title, bool withJwt)
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = title;
            document.Info.Version = "v1";
            if (!withJwt)
            {
                document.Servers = []; // the snapshot must not depend on the host that served it; paths start at /api
            }

            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            if (withJwt)
            {
                document.Components.SecuritySchemes[Bearer] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Description = "Access token from POST /api/v1/auth/login.",
                };
            }

            document.Components.SecuritySchemes[ApiKey] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "pgr_<id>_<secret>",
                Description = "An API key of the organization, created by an Owner or Admin (docs/api.md).",
            };
            document.Components.SecuritySchemes[ApiKeyHeader] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = ApiKeyAuthenticationHandler.HeaderName,
                Description = "The same API key in a header of its own.",
            };
            return Task.CompletedTask;
        });
        options.AddSchemaTransformer(async (schema, context, ct) =>
        {
            // Optional<T> is sent like T.
            var type = context.JsonTypeInfo.Type;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Optional<>))
            {
                var inner = await context.GetOrCreateSchemaAsync(type.GetGenericArguments()[0], null, ct);
                schema.Type = inner.Type | JsonSchemaType.Null;
                schema.Format = inner.Format;
                schema.Items = inner.Items;
            }
        });
        options.AddOperationTransformer((operation, context, _) =>
        {
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            var security = new List<OpenApiSecurityRequirement>();
            if (withJwt && metadata.OfType<IAuthorizeData>().Any())
            {
                security.Add(Requirement(Bearer, context.Document));
            }

            var access = metadata.OfType<ApiKeyAccess>().FirstOrDefault();
            if (access is not null)
            {
                var scope = ApiKeyScopes.Name(access.Scope);
                security.Add(Requirement(ApiKey, context.Document));
                security.Add(Requirement(ApiKeyHeader, context.Document));
                operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
                operation.Extensions["x-pingra-scope"] = new JsonNodeExtension(JsonValue.Create(scope));
                operation.Description = $"{operation.Description}\n\nWith an API key: needs the scope `{scope}`.".TrimStart();
            }

            if (security.Count > 0)
            {
                operation.Security = security;
            }

            if (access is not null || metadata.OfType<RateLimitedMetadata>().Any())
            {
                DescribeRateLimit(operation);
            }

            return Task.CompletedTask;
        });
    }

    private static OpenApiSecurityRequirement Requirement(string scheme, OpenApiDocument? document) =>
        new() { [new OpenApiSecuritySchemeReference(scheme, document)] = [] };

    /// <summary>The 429 answer of the limiter, with its headers (ADR 0019).</summary>
    private static void DescribeRateLimit(OpenApiOperation operation)
    {
        operation.Responses ??= [];
        if (!operation.Responses.TryGetValue("429", out var existing) || existing is not OpenApiResponse response)
        {
            var problem = operation.Responses.Values.OfType<OpenApiResponse>()
                .Select(r => r.Content?.TryGetValue(ProblemJson, out var media) == true ? media : null)
                .FirstOrDefault(m => m is not null);
            response = new OpenApiResponse { Content = new Dictionary<string, OpenApiMediaType> { [ProblemJson] = problem ?? new OpenApiMediaType() } };
            operation.Responses["429"] = response;
        }

        response.Description = "Too many requests: code `rate_limited`. Wait for Retry-After seconds.";
        response.Headers = new Dictionary<string, IOpenApiHeader>
        {
            ["Retry-After"] = Header("Seconds until a request is accepted again."),
            ["X-RateLimit-Limit"] = Header("Requests per minute of the tightest bucket."),
            ["X-RateLimit-Remaining"] = Header("Requests left in that bucket."),
            ["X-RateLimit-Reset"] = Header("Seconds until that bucket is full again."),
        };
    }

    private static OpenApiHeader Header(string description) =>
        new() { Description = description, Schema = new OpenApiSchema { Type = JsonSchemaType.Integer } };
}
