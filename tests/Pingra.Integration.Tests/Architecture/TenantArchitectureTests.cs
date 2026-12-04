using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Api.Organizations;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Architecture;

public sealed partial class TenantModelTests
{
    // Production code that may bypass the filters. Worker code paths are added here by name when they exist.
    // TenantDirectory: ids and times across tenants for the jobs of the Worker, and whether an unconfirmed user belongs anywhere.
    private static readonly string[] _filterBypassAllowed = ["TenantDirectory.cs", "PublicStatusReader.cs"];

    // Who may act in a tenant without a user. Abstractions.cs defines it, the jobs of the Worker use it.
    private static readonly string[] _systemTenantAllowed = ["Abstractions.cs", "MonitorCheckJob.cs", "DeliveryJob.cs", "RollupRun.cs", "RetentionRun.cs", "PublicStatusReader.cs"];

    // Raw SQL is not covered by query filters. RowLocks returns no data; the health check runs SELECT 1.
    // LeaseStore and DeliveryLeaseStore return ids and times across tenants (SKIP LOCKED), never content.
    private static readonly string[] _rawSqlAllowed = ["RowLocks.cs", "PostgresHealthCheck.cs", "LeaseStore.cs", "DeliveryLeaseStore.cs"];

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
            ["AlertChannel", "AlertDelivery", "AuditLogEntry", "CheckResult", "CheckRollup", "Incident", "Monitor", "MonitorAlertChannel", "OrganizationInvitation", "OrganizationMember", "StatusPage", "StatusPageMonitor"],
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

    [Fact]
    public void Raw_sql_is_not_used() => AssertOnlyIn(RawSqlPattern(), _rawSqlAllowed);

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

    [GeneratedRegex(@"IgnoreQueryFilters")]
    private static partial Regex BypassPattern();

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
