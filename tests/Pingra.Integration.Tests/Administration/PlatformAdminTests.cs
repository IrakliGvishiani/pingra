using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Analytics;
using Pingra.Infrastructure;
using Pingra.Infrastructure.Checks;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Administration;

/// <summary>
/// The platform admin endpoints (docs/plans.md, docs/role-matrix.md). The flag in the database decides on every request; the
/// claim in the token only tells the web app what to show.
/// </summary>
[Collection(AccountsCollection.Name)]
public sealed class PlatformAdminTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private const string Admin = "/api/v1/admin";

    private static string PlanPath(Guid org) => $"{Admin}/organizations/{org}/plan";

    private Task SetAdminFlagAsync(TestUser user, bool value) =>
        SqlAsync("UPDATE users SET is_platform_admin = @v WHERE id = @id", ("v", value), ("id", user.Id));

    /// <summary>A platform admin who signed in after the flag was set, so the token says so, too.</summary>
    private async Task<TestUser> NewPlatformAdminAsync()
    {
        var user = await NewUserAsync();
        await SetAdminFlagAsync(user, true);
        return await SignInAsync(user.Email);
    }

    private async Task<string> PlanOfAsync(Guid org) =>
        (string)(await SqlAsync("SELECT p.name FROM organizations o JOIN plans p ON p.id = o.plan_id WHERE o.id = @o", ("o", org)))!;

    private async Task<JsonElement?> FindListedAsync(TestUser admin, Guid org)
    {
        for (var page = 1; ; page++)
        {
            var response = await GetAsync($"{Admin}/organizations?page={page}&pageSize=100", admin);
            Assert.True(response.Status == HttpStatusCode.OK, response.Body);
            var items = response.Json.GetProperty("items").EnumerateArray().ToList();
            if (items.FirstOrDefault(i => i.GetProperty("id").GetGuid() == org) is { ValueKind: JsonValueKind.Object } found)
            {
                return found.Clone();
            }

            if (items.Count < 100)
            {
                return null;
            }
        }
    }

    private async Task<long> AuditCountAsync(Guid org) => (long)(await SqlAsync(
        "SELECT count(*) FROM audit_log WHERE organization_id = @o AND action = 'organization.plan_changed'", ("o", org)))!;

    public static TheoryData<string, string> Endpoints => new()
    {
        { "GET", $"{Admin}/organizations" },
        { "GET", $"{Admin}/plans" },
        { "PATCH", $"{Admin}/organizations/{Guid.Empty}/plan" },
    };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Anonymous_callers_get_401(string method, string path)
    {
        var response = await SendAsync(new HttpMethod(method), path, method == "PATCH" ? new { plan = "Pro" } : null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.Status);
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Signed_in_users_without_the_flag_get_403_whatever_their_role(string method, string path)
    {
        var owner = await NewUserAsync();
        await NewOrganizationAsync(owner);

        var response = await SendAsync(new HttpMethod(method), path, method == "PATCH" ? new { plan = "Pro" } : null, owner.AccessToken);

        AssertProblem(response, HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task An_owner_cannot_upgrade_their_own_organization()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);

        AssertProblem(await PatchAsync(PlanPath(org), new { plan = "Pro" }, owner), HttpStatusCode.Forbidden, "forbidden");

        Assert.Equal("Free", await PlanOfAsync(org));
        Assert.Equal(0, await AuditCountAsync(org));
    }

    [Fact]
    public async Task A_stale_admin_claim_is_not_trusted_and_a_fresh_flag_counts_at_once()
    {
        var admin = await NewPlatformAdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Admin}/plans", admin)).Status);

        // The flag is taken back while the token still says platform_admin: true.
        await SetAdminFlagAsync(admin, false);
        AssertProblem(await GetAsync($"{Admin}/plans", admin), HttpStatusCode.Forbidden, "forbidden");
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        AssertProblem(await PatchAsync(PlanPath(org), new { plan = "Pro" }, admin), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal("Free", await PlanOfAsync(org));

        // The other way round: granted after sign-in, the token says false, the database says true.
        var promoted = await NewUserAsync();
        await SetAdminFlagAsync(promoted, true);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Admin}/plans", promoted)).Status);
    }

    [Fact]
    public async Task An_api_key_is_never_accepted_even_of_an_admin()
    {
        var admin = await NewPlatformAdminAsync();
        var org = await NewOrganizationAsync(admin);
        var created = await PostAsync($"{Orgs}/{org}/api-keys", new { name = "CI", scopes = new[] { "monitors:read", "monitors:write" } }, admin);
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var key = created.Text("key");

        foreach (var (method, path) in new[] { ("GET", $"{Admin}/organizations"), ("GET", $"{Admin}/plans"), ("PATCH", PlanPath(org)) })
        {
            var response = await SendAsync(new HttpMethod(method), path, method == "PATCH" ? new { plan = "Pro" } : null, key);
            AssertProblem(response, HttpStatusCode.Unauthorized, "api_key_not_accepted");
        }

        Assert.Equal("Free", await PlanOfAsync(org));
    }

    [Fact]
    public async Task The_list_shows_every_organization_with_owner_plan_and_monitor_count()
    {
        var admin = await NewPlatformAdminAsync();
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = await PostAsync($"{Orgs}/{org}/monitors", new { name = "API", url = "https://example.com/health", intervalSeconds = 300 }, owner);
        Assert.Equal(HttpStatusCode.Created, monitor.Status);

        var listed = await FindListedAsync(admin, org);

        Assert.NotNull(listed);
        var row = listed.Value;
        Assert.Equal("Acme", row.GetProperty("name").GetString());
        Assert.StartsWith("org-", row.GetProperty("slug").GetString(), StringComparison.Ordinal);
        Assert.Equal("Free", row.GetProperty("planName").GetString());
        Assert.Equal(owner.Email, row.GetProperty("ownerEmail").GetString());
        Assert.Equal(1, row.GetProperty("monitorCount").GetInt32());
        Assert.True(row.TryGetProperty("createdAt", out _));
        Assert.Equal(
            ["createdAt", "id", "monitorCount", "name", "ownerEmail", "planId", "planName", "slug"],
            row.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_list_is_paged()
    {
        var admin = await NewPlatformAdminAsync();
        var owner = await NewUserAsync();
        await NewOrganizationAsync(owner);
        await NewOrganizationAsync(owner);

        var first = await GetAsync($"{Admin}/organizations?page=1&pageSize=1", admin);
        var second = await GetAsync($"{Admin}/organizations?page=2&pageSize=1", admin);

        Assert.Equal((1, 1), (first.Json.GetProperty("items").GetArrayLength(), first.Json.GetProperty("pageSize").GetInt32()));
        Assert.True(first.Json.GetProperty("totalCount").GetInt32() >= 2);
        Assert.NotEqual(
            first.Json.GetProperty("items")[0].GetProperty("id").GetGuid(), second.Json.GetProperty("items")[0].GetProperty("id").GetGuid());
        AssertField(await GetAsync($"{Admin}/organizations?pageSize=101", admin), "pageSize", "out_of_range");
    }

    [Fact]
    public async Task The_plans_are_listed_with_their_limits()
    {
        var admin = await NewPlatformAdminAsync();

        var plans = (await GetAsync($"{Admin}/plans", admin)).Json.EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);

        Assert.Equal(["Free", "Pro"], plans.Keys.Order(StringComparer.Ordinal));
        int[] Limits(JsonElement p) =>
        [
            .. new[] { "maxMonitors", "minIntervalSeconds", "rawRetentionDays", "maxChannels", "maxApiKeys", "maxStatusPages", "apiRequestsPerMinute", "requestRunsPerMinute", "requestRunsPerDay", "requestHistorySize" }
                .Select(n => p.GetProperty(n).GetInt32()),
        ];
        Assert.Equal([5, 300, 7, 1, 1, 1, 60, 10, 100, 20], Limits(plans["Free"]));
        Assert.Equal([50, 30, 30, 10, 10, 5, 600, 60, 2000, 200], Limits(plans["Pro"]));
    }

    [Fact]
    public async Task A_plan_change_by_name_or_id_is_applied_and_audited_with_who_and_both_plans()
    {
        var admin = await NewPlatformAdminAsync();
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);

        var upgraded = await PatchAsync(PlanPath(org), new { plan = "Pro" }, admin);
        Assert.True(upgraded.Status == HttpStatusCode.OK, upgraded.Body);
        Assert.Equal(("Pro", owner.Email), (upgraded.Text("planName"), upgraded.Text("ownerEmail")));
        Assert.Equal("Pro", (await GetAsync($"{Orgs}/{org}", owner)).Json.GetProperty("plan").GetProperty("name").GetString());

        var freeId = (await GetAsync($"{Admin}/plans", admin)).Json.EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Free")
            .GetProperty("id").GetGuid();
        Assert.Equal("Free", (await PatchAsync(PlanPath(org), new { plan = freeId.ToString() }, admin)).Text("planName"));

        // Setting the plan it already has changes nothing and records nothing.
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(PlanPath(org), new { plan = "Free" }, admin)).Status);

        var entries = (string?)await SqlAsync(
            """
            SELECT string_agg(user_id::text || ' ' || entity || ' ' || entity_id || ' ' || details, ';' ORDER BY created_at, id)
            FROM audit_log WHERE organization_id = @o AND action = 'organization.plan_changed'
            """,
            ("o", org));
        Assert.Equal($"{admin.Id} organization {org} Free -> Pro;{admin.Id} organization {org} Pro -> Free", entries);
    }

    [Fact]
    public async Task Unknown_plans_are_400_and_unknown_organizations_404()
    {
        var admin = await NewPlatformAdminAsync();
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);

        AssertField(await PatchAsync(PlanPath(org), new { plan = "Enterprise" }, admin), "plan", "unknown_plan");
        AssertField(await PatchAsync(PlanPath(org), new { plan = Guid.NewGuid().ToString() }, admin), "plan", "unknown_plan");
        AssertField(await PatchAsync(PlanPath(org), new { plan = " " }, admin), "plan", "required");
        AssertField(await PatchAsync(PlanPath(org), new { }, admin), "plan", "required");
        AssertProblem(await PatchAsync(PlanPath(Guid.CreateVersion7()), new { plan = "Pro" }, admin), HttpStatusCode.NotFound, "organization_not_found");

        Assert.Equal("Free", await PlanOfAsync(org));
        Assert.Equal(0, await AuditCountAsync(org));
    }

    /// <summary>
    /// A downgrade deletes and pauses nothing. New creations above the new limits are refused at once, an existing monitor with an
    /// interval below the new minimum can still be edited as long as its interval stays, and retention reads the new plan.
    /// </summary>
    [Fact]
    public async Task A_downgrade_keeps_everything_refuses_new_creations_above_the_limits_and_applies_the_new_retention()
    {
        var admin = await NewPlatformAdminAsync();
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(PlanPath(org), new { plan = "Pro" }, admin)).Status);
        var monitors = $"{Orgs}/{org}/monitors";
        var ids = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            var created = await PostAsync(monitors, new { name = $"M{i}", url = "https://example.com/health", intervalSeconds = 30 }, owner);
            Assert.True(created.Status == HttpStatusCode.Created, created.Body);
            ids.Add(created.Text("id"));
        }

        var channels = $"{Orgs}/{org}/channels";
        for (var i = 0; i < 2; i++)
        {
            var channel = await PostAsync(channels, new { type = "Email", name = $"C{i}", target = owner.Email }, owner);
            Assert.True(channel.Status == HttpStatusCode.Created, channel.Body);
        }

        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(PlanPath(org), new { plan = "Free" }, admin)).Status);

        // Nothing was deleted or paused.
        Assert.Equal(6L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o AND NOT is_paused", ("o", org)));
        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM alert_channels WHERE organization_id = @o", ("o", org)));
        Assert.Equal(6, (await GetAsync(monitors, owner)).Json.GetProperty("totalCount").GetInt32());

        // The next request already sees the new limits.
        var refused = await PostAsync(monitors, new { name = "M7", url = "https://example.com/health", intervalSeconds = 300 }, owner);
        AssertProblem(refused, HttpStatusCode.Forbidden, "plan_limit_reached");
        Assert.Equal((5, 6), (refused.Json.GetProperty("limit").GetInt32(), refused.Json.GetProperty("usage").GetInt32()));
        AssertProblem(
            await PostAsync(channels, new { type = "Email", name = "C3", target = owner.Email }, owner), HttpStatusCode.Forbidden, "plan_limit_reached");

        // An existing monitor keeps its 30 s interval and can still be renamed; a new short interval is refused.
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync($"{monitors}/{ids[0]}", new { name = "Renamed" }, owner)).Status);
        AssertField(await PatchAsync($"{monitors}/{ids[0]}", new { intervalSeconds = 60 }, owner), "intervalSeconds", "interval_below_plan_minimum");

        // Retention reads the plan on every run, through the reader of the Worker, as the application role.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = PostgresFixture.AppConnectionString(Fixture.Factory.DatabaseConnectionString),
            })
            .Build();
        await using var worker = new ServiceCollection().AddLogging().AddPingraPersistence(configuration).AddPingraAnalytics().BuildServiceProvider();
        await using var scope = worker.CreateAsyncScope();
        var retention = (await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListOrganizationsAsync(Ct)).Single(o => o.Id == org);
        Assert.Equal(7, retention.RawRetentionDays);
    }
}
