using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Api.Auth;
using Pingra.Api.Organizations;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.ApiKeys;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Architecture;

public sealed partial class TenantModelTests
{
    // Production code that may bypass the filters. Worker code paths are added here by name when they exist.
    // TenantDirectory: ids and times across tenants for the jobs of the Worker, and whether an unconfirmed user belongs anywhere.
    // ApiKeyStores: the lookup of a presented key by its prefix, before its organization is known (ADR 0018).
    // PlatformOrganizations: the list of the platform admin across tenants (docs/plans.md); behind the PlatformAdmin policy only.
    private static readonly string[] _filterBypassAllowed =
        ["TenantDirectory.cs", "PublicStatusReader.cs", "ApiKeyStores.cs", "OperationalReadings.cs", "PlatformOrganizations.cs"];

    // Who may act in a tenant without being a member. Abstractions.cs defines it, the jobs of the Worker use it. ChangeOrganizationPlan:
    // a platform admin (checked against the database by the PlatformAdmin policy) changes the plan of an organization of others.
    private static readonly string[] _systemTenantAllowed = ["Abstractions.cs", "MonitorCheckJob.cs", "DeliveryJob.cs", "RollupRun.cs", "RetentionRun.cs", "PublicStatusReader.cs", "AuthenticateApiKey.cs", "ChangeOrganizationPlan.cs"];

    // Raw SQL is not covered by query filters. RowLocks returns no data; the health check runs SELECT 1.
    // LeaseStore and DeliveryLeaseStore return ids and times across tenants (SKIP LOCKED), never content.
    // RowSecuritySession sends only set_config with the settings of the scope (ADR 0020).
    private static readonly string[] _rawSqlAllowed = ["RowLocks.cs", "PostgresHealthCheck.cs", "LeaseStore.cs", "DeliveryLeaseStore.cs", "RowSecuritySession.cs"];

    // The way past row level security (ADR 0020): the same cross-tenant reads that skip the query filters, and nothing else.
    private static readonly string[] _systemAccessAllowed =
        ["SystemAccess.cs", "RowSecuritySession.cs", "DependencyInjection.cs", "ApiKeyStores.cs", "PublicStatusReader.cs", "TenantDirectory.cs", "LeaseStore.cs", "DeliveryLeaseStore.cs", "OperationalReadings.cs", "PlatformOrganizations.cs"];

    private static PingraDbContext CreateContext()
    {
        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder.UsePingraPostgres("Host=unused");
        return new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation());
    }

    [Fact]
    public void Every_entity_with_an_OrganizationId_is_a_tenant_entity_with_the_filter()
    {
        using var db = CreateContext();
        var candidates = db.Model.GetEntityTypes()
            .Where(t => t.FindProperty(nameof(ITenantEntity.OrganizationId)) is not null || typeof(ITenantEntity).IsAssignableFrom(t.ClrType))
            .ToList();

        Assert.Equal(
            ["AlertChannel", "AlertDelivery", "ApiKey", "AuditLogEntry", "CheckResult", "CheckRollup", "Incident", "Monitor", "MonitorAlertChannel", "OrganizationInvitation", "OrganizationMember", "RequestRun", "StatusPage", "StatusPageMonitor"],
            candidates.Select(t => t.ClrType.Name).Order(StringComparer.Ordinal));
        Assert.All(candidates, type =>
        {
            Assert.True(typeof(ITenantEntity).IsAssignableFrom(type.ClrType), $"{type.ClrType.Name} must implement ITenantEntity");
            AssertFiltered(type.FindDeclaredQueryFilter(PingraDbContext.TenantFilter)?.Expression?.ToString(), type.ClrType.Name);
        });
    }

    [Fact]
    public void The_organization_itself_is_filtered()
    {
        using var db = CreateContext();
        var filter = db.Model.FindEntityType(typeof(Organization))!.FindDeclaredQueryFilter(PingraDbContext.TenantFilter);
        AssertFiltered(filter?.Expression?.ToString(), nameof(Organization));
    }

    [Fact]
    public void Query_filters_are_not_bypassed() => AssertOnlyIn(BypassPattern(), _filterBypassAllowed);

    /// <summary>
    /// The public status page is the only request path that reads without a member. Its reader may skip the filters once: to find
    /// a published page by slug, in the status_pages table only. Everything else it reads inside that one organization.
    /// </summary>
    [Fact]
    public void The_public_status_reader_bypasses_the_filters_once_and_only_for_published_pages()
    {
        var source = File.ReadAllText(SourceFile("PublicStatusReader.cs"));
        Assert.Single(BypassPattern().Matches(source));
        Assert.Single(PublishedPageLookupPattern().Matches(source));
        Assert.Single(SystemTenantPattern().Matches(source));
    }

    /// <summary>A presented key is found by its non-secret prefix and nothing else; the tenant is entered only after the secret matched.</summary>
    [Fact]
    public void Api_keys_are_looked_up_across_organizations_once_and_only_by_prefix()
    {
        var source = File.ReadAllText(SourceFile("ApiKeyStores.cs"));
        Assert.Single(BypassPattern().Matches(source));
        Assert.Single(KeyLookupPattern().Matches(source));

        var authentication = File.ReadAllText(SourceFile("AuthenticateApiKey.cs"));
        Assert.Single(SystemTenantPattern().Matches(authentication));
        Assert.True(
            authentication.IndexOf("ApiKeyVerdict.WrongSecret", StringComparison.Ordinal) < authentication.IndexOf("EnterAsSystem", StringComparison.Ordinal),
            "The tenant must be entered only after the secret was verified.");
    }

    /// <summary>
    /// The platform list opens the way past row level security once, reads three tables past the filters inside it (organizations,
    /// their owners, their monitor count) and returns no content of a tenant beyond that. Only the admin use cases may ask it.
    /// </summary>
    [Fact]
    public void The_platform_list_bypasses_once_and_only_the_admin_use_cases_use_it()
    {
        var source = File.ReadAllText(SourceFile("PlatformOrganizations.cs"));
        Assert.Single(SystemOpenPattern().Matches(source));
        Assert.Equal(3, BypassPattern().Matches(source).Count);
        AssertOnlyIn(
            PlatformDirectoryPattern(),
            ["PlatformAdminContracts.cs", "PlatformOrganizations.cs", "DependencyInjection.cs", "ListPlatformOrganizations.cs", "ChangeOrganizationPlan.cs"]);
        AssertOnlyIn(AdminUseCasePattern(), ["ListPlatformOrganizations.cs", "ChangeOrganizationPlan.cs", "ListPlans.cs", "ApplicationServices.cs", "AdminEndpoints.cs"]);
    }

    /// <summary>The plan change enters the organization once, and only after the plan was found (an unknown plan never enters).</summary>
    [Fact]
    public void The_plan_change_enters_the_organization_once()
    {
        var source = File.ReadAllText(SourceFile("ChangeOrganizationPlan.cs"));
        Assert.Single(SystemTenantPattern().Matches(source));
        Assert.True(
            source.IndexOf("FindPlan(all, plan)", StringComparison.Ordinal) < source.IndexOf("EnterAsSystem", StringComparison.Ordinal),
            "The plan must be resolved before the organization is entered.");
    }

    [Fact]
    public void Raw_sql_is_not_used() => AssertOnlyIn(RawSqlPattern(), _rawSqlAllowed);

    [Fact]
    public void Only_named_classes_pass_by_row_level_security() => AssertOnlyIn(SystemAccessPattern(), _systemAccessAllowed);

    [Fact]
    public void Only_named_classes_act_in_a_tenant_without_a_user() => AssertOnlyIn(SystemTenantPattern(), _systemTenantAllowed);

    private static void AssertFiltered(string? filter, string entity) =>
        Assert.True(filter?.Contains("TenantId", StringComparison.Ordinal) == true, $"{entity} has no tenant filter");

    private static void AssertOnlyIn(Regex pattern, string[] allowed)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        var files = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        Assert.True(files.Count > 30, "The source scan found suspiciously few files.");

        Assert.Empty(files.Where(f => pattern.IsMatch(File.ReadAllText(f))).Select(f => Path.GetFileName(f)).Except(allowed));
    }

    private static string SourceFile(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), name, SearchOption.AllDirectories).Single();
    }

    [GeneratedRegex(@"StatusPages\s*\.IgnoreQueryFilters\(\)[^;]*\.Where\(p => p\.IsPublished && p\.Slug == ")]
    private static partial Regex PublishedPageLookupPattern();

    [GeneratedRegex(@"ApiKeys\.IgnoreQueryFilters\(\)\.SingleOrDefaultAsync\(k => k\.Prefix == prefix, ct\)")]
    private static partial Regex KeyLookupPattern();

    [GeneratedRegex(@"system\.Open\(\)")]
    private static partial Regex SystemOpenPattern();

    [GeneratedRegex(@"\bIPlatformOrganizations\b")]
    private static partial Regex PlatformDirectoryPattern();

    [GeneratedRegex(@"\b(ListPlatformOrganizations|ChangeOrganizationPlan|ListPlans)\b")]
    private static partial Regex AdminUseCasePattern();

    [GeneratedRegex(@"IgnoreQueryFilters")]
    private static partial Regex BypassPattern();

    [GeneratedRegex(@"\bSystemAccess\b")]
    private static partial Regex SystemAccessPattern();

    [GeneratedRegex(@"EnterAsSystem")]
    private static partial Regex SystemTenantPattern();

    [GeneratedRegex(@"FromSql|SqlQuery|ExecuteSql|NpgsqlCommand|CreateCommand")]
    private static partial Regex RawSqlPattern();
}

[Collection(AccountsCollection.Name)]
public sealed class EndpointArchitectureTests(AccountsFixture fixture)
{
    // Deliberately public, everything else must require authorization.
    private static readonly string[] _anonymous =
    [
        "/api/v1/auth/register", "/api/v1/auth/confirm-email", "/api/v1/auth/resend-confirmation", "/api/v1/auth/login",
        "/api/v1/auth/refresh", "/api/v1/auth/logout", "/api/v1/auth/forgot-password", "/api/v1/auth/reset-password",
        "/api/v1/invitations/preview", // the token is the authorization
        "/api/v1/public/status/{slug}", // published status pages, read model of public fields only
    ];

    // The only endpoints that accept API keys, with the scope each needs (docs/role-matrix.md, ADR 0018). Everything else refuses a
    // key before the database is asked. Adding an endpoint here is a decision, not a side effect.
    private static readonly string[] _apiKeyEndpoints =
    [
        "GET {org}/monitors monitors:read",
        "POST {org}/monitors monitors:write",
        "GET {org}/monitors/{monitorId:guid} monitors:read",
        "PATCH {org}/monitors/{monitorId:guid} monitors:write",
        "DELETE {org}/monitors/{monitorId:guid} monitors:write",
        "POST {org}/monitors/{monitorId:guid}/pause monitors:write",
        "POST {org}/monitors/{monitorId:guid}/resume monitors:write",
        "POST {org}/monitors/{monitorId:guid}/check-now monitors:write",
        "GET {org}/monitors/{monitorId:guid}/results results:read",
        "GET {org}/monitors/{monitorId:guid}/stats results:read",
        "GET {org}/monitors/{monitorId:guid}/chart results:read",
        "GET {org}/chart-summary results:read",
        "GET {org}/incidents incidents:read",
        "GET {org}/incidents/{incidentId:guid} incidents:read",
    ];

    private List<RouteEndpoint> Endpoints() =>
        [.. fixture.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/", StringComparison.Ordinal))];

    [Fact]
    public void Every_endpoint_is_either_listed_as_public_or_requires_authorization()
    {
        var open = Endpoints()
            .Where(e => e.Metadata.GetMetadata<IAuthorizeData>() is null)
            .Select(e => e.RoutePattern.RawText!.TrimEnd('/'));
        Assert.Equal(_anonymous.Order(StringComparer.Ordinal), open.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Only_the_listed_endpoints_accept_api_keys_and_each_also_checks_the_organization()
    {
        var policies = fixture.Factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var accepting = Endpoints().Where(e => e.Metadata.GetMetadata<ApiKeyAccess>() is not null).ToList();

        Assert.Equal(
            _apiKeyEndpoints.Order(StringComparer.Ordinal),
            accepting.Select(e => string.Join(
                    ' ',
                    e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()!.HttpMethods.Single(),
                    e.RoutePattern.RawText!.TrimEnd('/').Replace("/api/v1/organizations/{orgId:guid}", "{org}", StringComparison.Ordinal),
                    ApiKeyScopes.Name(e.Metadata.GetMetadata<ApiKeyAccess>()!.Scope)))
                .Order(StringComparer.Ordinal));
        foreach (var endpoint in accepting)
        {
            var policy = await AuthorizationPolicy.CombineAsync(policies, endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
            Assert.Contains(policy!.Requirements, r => r is OrganizationRequirement);
        }
    }

    /// <summary>
    /// The routes of the platform admin cross tenants, so each needs the PlatformAdmin policy (the flag, read from the database on
    /// every request) and none accepts an API key. No other route uses that policy, so it cannot be mistaken for a tenant check.
    /// </summary>
    [Fact]
    public async Task Every_admin_route_requires_the_platform_admin_policy_and_refuses_api_keys()
    {
        var policies = fixture.Factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var admin = new List<string>();
        foreach (var endpoint in Endpoints())
        {
            var policy = await AuthorizationPolicy.CombineAsync(policies, endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
            var isAdminRoute = endpoint.RoutePattern.RawText!.StartsWith("/api/v1/admin/", StringComparison.Ordinal);
            Assert.True(
                isAdminRoute == (policy?.Requirements.Any(r => r is Pingra.Api.Administration.PlatformAdminRequirement) == true),
                $"{endpoint.RoutePattern.RawText}: the PlatformAdmin policy belongs to the admin routes and only to them");
            if (isAdminRoute)
            {
                Assert.Null(endpoint.Metadata.GetMetadata<ApiKeyAccess>());
                Assert.DoesNotContain(policy!.Requirements, r => r is OrganizationRequirement);
                admin.Add($"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {endpoint.RoutePattern.RawText}");
            }
        }

        Assert.Equal(
            ["GET /api/v1/admin/organizations", "GET /api/v1/admin/plans", "PATCH /api/v1/admin/organizations/{organizationId:guid}/plan"],
            admin.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The request runner sends requests of the server's choice of the member (ADR 0023): every one of its routes needs the RunRequests
    /// action (Member and above) and none accepts an API key, whatever its scopes. The list is complete.
    /// </summary>
    [Fact]
    public async Task Every_request_runner_route_requires_a_member_and_refuses_api_keys()
    {
        var policies = fixture.Factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var runner = new List<string>();
        foreach (var endpoint in Endpoints().Where(e => e.RoutePattern.RawText!.Contains("/requests", StringComparison.Ordinal)))
        {
            var policy = await AuthorizationPolicy.CombineAsync(policies, endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
            Assert.Contains(policy!.Requirements, r => r is OrganizationRequirement { Action: Pingra.Domain.Organizations.OrganizationAction.RunRequests });
            Assert.Null(endpoint.Metadata.GetMetadata<ApiKeyAccess>());
            runner.Add($"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {endpoint.RoutePattern.RawText!.Replace("/api/v1/organizations/{orgId:guid}", "{org}", StringComparison.Ordinal)}");
        }

        Assert.Equal(
            [
                "DELETE {org}/requests/history", "DELETE {org}/requests/history/{runId:guid}", "GET {org}/requests/history",
                "GET {org}/requests/history/{runId:guid}", "POST {org}/requests/monitor", "POST {org}/requests/run",
            ],
            runner.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Every_route_with_an_organization_id_verifies_membership()
    {
        var policies = fixture.Factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var tenantRoutes = Endpoints().Where(e => e.RoutePattern.RawText!.Contains("orgId", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(tenantRoutes);

        foreach (var endpoint in tenantRoutes)
        {
            Assert.Contains(OrganizationEndpoints.TenantPrefix, endpoint.RoutePattern.RawText!, StringComparison.Ordinal);
            var policy = await AuthorizationPolicy.CombineAsync(policies, endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
            Assert.Contains(policy!.Requirements, r => r is OrganizationRequirement);
        }
    }

    [Fact]
    public async Task OpenApi_document_describes_every_endpoint_and_the_bearer_scheme()
    {
        var json = await fixture.Http.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var paths = document.RootElement.GetProperty("paths");

        Assert.All(Endpoints(), e => Assert.True(
            paths.TryGetProperty(e.RoutePattern.RawText!.Replace(":guid", string.Empty, StringComparison.Ordinal).TrimEnd('/'), out _),
            $"{e.RoutePattern.RawText} is missing"));
        Assert.Equal(
            "bearer", document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty("scheme").GetString());
        Assert.True(paths.GetProperty("/api/v1/auth/me").GetProperty("get").TryGetProperty("security", out _));
        Assert.False(paths.GetProperty("/api/v1/auth/login").GetProperty("post").TryGetProperty("security", out _));
    }

    [Fact]
    public async Task OpenApi_document_describes_a_partial_update_like_the_json_that_is_sent()
    {
        var json = await fixture.Http.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        Assert.False(schemas.GetProperty("UpdateMonitorInput").TryGetProperty("required", out _));
        Assert.False(schemas.GetProperty("MonitorHeaderInput").TryGetProperty("required", out _));
        var optional = schemas.EnumerateObject().Where(s => s.Name.StartsWith("OptionalOf", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(optional);
        Assert.All(optional, s => Assert.False(s.Value.TryGetProperty("properties", out _), s.Name));
        Assert.Equal(
            "#/components/schemas/MonitorHeaderInput",
            schemas.GetProperty("OptionalOfIReadOnlyListOfMonitorHeaderInput").GetProperty("items").GetProperty("$ref").GetString());
    }
}
