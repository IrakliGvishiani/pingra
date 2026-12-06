using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Monitors;
using Pingra.Integration.Tests.RateLimiting;

namespace Pingra.Integration.Tests.ApiKeys;

public sealed record CreatedKey(Guid Id, string Key, string Prefix);

/// <summary>Runs on a frozen clock: only <see cref="AccountsTest.Advance"/> moves time.</summary>
public abstract class ApiKeysTest : MonitorsTest
{
    protected ApiKeysTest(AccountsFixture fixture)
        : base(fixture) => fixture.Time.Freeze();

    protected static readonly string[] AllScopes = ["monitors:read", "monitors:write", "results:read", "incidents:read"];

    protected static string Keys(Guid org) => $"{Orgs}/{org}/api-keys";

    protected async Task<CreatedKey> CreateKeyAsync(Guid org, TestUser user, string[]? scopes = null, DateTimeOffset? expiresAt = null)
    {
        var response = await PostAsync(Keys(org), new { name = "CI", scopes = scopes ?? AllScopes, expiresAt }, user);
        Assert.True(response.Status == HttpStatusCode.Created, response.Body);
        var key = response.Json.GetProperty("apiKey");
        return new CreatedKey(key.GetProperty("id").GetGuid(), response.Text("key"), key.GetProperty("prefix").GetString()!);
    }

    /// <summary>A request that carries only the key, as a program would send it.</summary>
    protected async Task<ApiResponse> WithKeyAsync(
        HttpMethod method, string path, string key, object? body = null, bool header = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (header)
        {
            request.Headers.Add("X-Api-Key", key);
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        using var response = await Fixture.Http.SendAsync(request, Ct);
        return new ApiResponse(
            response.StatusCode, await response.Content.ReadAsStringAsync(Ct), response.Headers, response.Content.Headers.ContentType?.MediaType);
    }

    protected Task<ApiResponse> GetWithKeyAsync(string path, string key) => WithKeyAsync(HttpMethod.Get, path, key);

    protected async Task<Guid> InsertIncidentAsync(Guid org, string monitorId)
    {
        var id = Guid.NewGuid();
        await SqlAsync(
            "INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, cause, failed_checks) VALUES (@id, @o, @m, 'Open', now(), 'Timeout', 1)",
            ("id", id), ("o", org), ("m", Guid.Parse(monitorId)));
        return id;
    }
}

[Collection(AccountsCollection.Name)]
public sealed class ApiKeyManagementTests(AccountsFixture fixture) : ApiKeysTest(fixture)
{
    [Theory]
    [InlineData("Owner")]
    [InlineData("Admin")]
    public async Task Owners_and_Admins_create_a_key_that_is_shown_once(string role)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var user = role == "Owner" ? owner : await NewMemberAsync(org, owner, role);

        var expiry = Fixture.Time.GetUtcNow().AddDays(30);
        var created = await PostAsync(Keys(org), new { name = " Deploy ", scopes = new[] { "results:read", "monitors:read" }, expiresAt = expiry }, user);

        Assert.Equal(HttpStatusCode.Created, created.Status);
        var key = created.Text("key");
        var apiKey = created.Json.GetProperty("apiKey");
        Assert.Matches("^pgr_[0-9a-f]{16}_[0-9a-f]{64}$", key);
        Assert.Equal(key[..20], apiKey.GetProperty("prefix").GetString());
        Assert.Equal("Deploy", apiKey.GetProperty("name").GetString());
        Assert.Equal(["monitors:read", "results:read"], apiKey.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(expiry, apiKey.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, apiKey.GetProperty("lastUsedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, apiKey.GetProperty("revokedAt").ValueKind);
        Assert.Equal($"{Keys(org)}/{apiKey.GetProperty("id").GetGuid()}", created.Headers.Location?.ToString());

        // Afterwards only the prefix is ever shown, and the database has only the hash.
        var secret = key[21..];
        var list = await GetAsync(Keys(org), user);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.DoesNotContain(secret, list.Body, StringComparison.Ordinal);
        Assert.False(list.Json[0].TryGetProperty("key", out _));
        Assert.Equal(key[..20], list.Json[0].GetProperty("prefix").GetString());
        var row = (string)(await SqlAsync("SELECT k::text FROM api_keys k WHERE organization_id = @o", ("o", org)))!;
        Assert.DoesNotContain(secret, row, StringComparison.Ordinal);
        Assert.Equal(32, ((byte[])(await SqlAsync("SELECT key_hash FROM api_keys WHERE organization_id = @o", ("o", org)))!).Length);
        Assert.Equal("api_key.created", await SqlAsync(
            "SELECT string_agg(action, ';') FROM audit_log WHERE organization_id = @o AND entity = 'api_key'", ("o", org)));
    }

    [Theory]
    [InlineData("Member")]
    [InlineData("Viewer")]
    public async Task Members_and_Viewers_cannot_see_create_or_revoke_keys(string role)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var key = await CreateKeyAsync(org, owner);
        var member = await NewMemberAsync(org, owner, role);

        AssertProblem(await GetAsync(Keys(org), member), HttpStatusCode.Forbidden, "forbidden");
        AssertProblem(await PostAsync(Keys(org), new { name = "x", scopes = AllScopes }, member), HttpStatusCode.Forbidden, "forbidden");
        AssertProblem(await DeleteAsync($"{Keys(org)}/{key.Id}", member), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM api_keys WHERE organization_id = @o AND revoked_at IS NULL", ("o", org)));
    }

    [Fact]
    public async Task Invalid_input_has_field_codes()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);

        AssertField(await PostAsync(Keys(org), new { name = "", scopes = AllScopes }, owner), "name", "required");
        AssertField(await PostAsync(Keys(org), new { name = "x", scopes = new[] { "users:write" } }, owner), "scopes", "invalid_value");
        AssertField(await PostAsync(Keys(org), new { name = "x", scopes = Array.Empty<string>() }, owner), "scopes", "required");
        AssertField(
            await PostAsync(Keys(org), new { name = "x", scopes = AllScopes, expiresAt = Fixture.Time.GetUtcNow() }, owner),
            "expiresAt",
            "out_of_range");
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM api_keys WHERE organization_id = @o", ("o", org)));
    }

    [Fact]
    public async Task The_plan_limits_active_keys_and_revoked_keys_do_not_count()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var first = await CreateKeyAsync(org, owner);

        var second = await PostAsync(Keys(org), new { name = "two", scopes = AllScopes }, owner);
        AssertProblem(second, HttpStatusCode.Forbidden, "plan_limit_reached");
        Assert.Equal(1, second.Json.GetProperty("limit").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Keys(org)}/{first.Id}", owner)).Status);
        await CreateKeyAsync(org, owner);
    }

    [Fact]
    public async Task Revoking_works_at_once_is_audited_and_is_listed()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var key = await CreateKeyAsync(org, owner);
        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync(Root(org), key.Key)).Status);

        Advance(1);
        var revokedAt = Fixture.Time.GetUtcNow();
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Keys(org)}/{key.Id}", owner)).Status);

        Advance(1);
        AssertProblem(await GetWithKeyAsync(Root(org), key.Key), HttpStatusCode.Unauthorized, "invalid_api_key");
        var listed = (await GetAsync(Keys(org), owner)).Json[0];
        Assert.Equal(revokedAt, listed.GetProperty("revokedAt").GetDateTimeOffset());
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Keys(org)}/{key.Id}", owner)).Status);
        Assert.Equal("api_key.created;api_key.revoked;api_key.rejected(revoked)", await SqlAsync(
            "SELECT string_agg(action || coalesce('(' || details || ')', ''), ';' ORDER BY created_at, id) FROM audit_log WHERE organization_id = @o AND entity = 'api_key'",
            ("o", org)));
    }

    [Fact]
    public async Task Keys_of_another_organization_cannot_be_listed_or_revoked()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var key = await CreateKeyAsync(org, owner);
        var stranger = await NewUserAsync();
        var otherOrg = await NewOrganizationAsync(stranger);

        AssertProblem(await DeleteAsync($"{Keys(otherOrg)}/{key.Id}", stranger), HttpStatusCode.NotFound, "api_key_not_found");
        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync(Root(org), key.Key)).Status);
        Assert.Equal(0, (await GetAsync(Keys(otherOrg), stranger)).Json.GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(Keys(org), stranger)).Status);
    }
}

[Collection(AccountsCollection.Name)]
public sealed class ApiKeyAuthenticationTests(AccountsFixture fixture) : ApiKeysTest(fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_key_works_as_a_bearer_token_and_in_the_X_Api_Key_header(bool header)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await CreateAsync(org, owner);
        var key = await CreateKeyAsync(org, owner);

        using var log = new MeasurementLog(Fixture.Factory.Services.GetRequiredService<IMeterFactory>());
        var response = await WithKeyAsync(HttpMethod.Get, Root(org), key.Key, header: header);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal(1, log.Sum("pingra.api_keys.authentications", "outcome=success"));
        Assert.Equal(1, response.Json.GetProperty("totalCount").GetInt32());
    }

    public static TheoryData<string> Garbage => new()
    {
        "pgr_0000000000000000_" + new string('0', 64),
        "pgr_short",
        "not-a-key",
    };

    [Theory]
    [MemberData(nameof(Garbage))]
    public async Task Unknown_and_malformed_keys_get_the_same_401(string value)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        using var log = new MeasurementLog(Fixture.Factory.Services.GetRequiredService<IMeterFactory>());

        // A bearer value that is not a key is taken for an access token.
        AssertProblem(await GetWithKeyAsync(Root(org), value), HttpStatusCode.Unauthorized, value.StartsWith("pgr_", StringComparison.Ordinal) ? "invalid_api_key" : "unauthorized");
        AssertProblem(await WithKeyAsync(HttpMethod.Get, Root(org), value, header: true), HttpStatusCode.Unauthorized, "invalid_api_key");
        Assert.Equal(value.StartsWith("pgr_", StringComparison.Ordinal) ? 2 : 1, log.Sum("pingra.api_keys.authentications", "outcome=invalid"));
    }

    [Fact]
    public async Task A_wrong_secret_with_a_real_prefix_is_refused_and_not_audited()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var key = await CreateKeyAsync(org, owner);
        var wrong = key.Key[..21] + new string(key.Key[21] == 'a' ? 'b' : 'a', 64);

        AssertProblem(await GetWithKeyAsync(Root(org), wrong), HttpStatusCode.Unauthorized, "invalid_api_key");
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM audit_log WHERE organization_id = @o AND action = 'api_key.rejected'", ("o", org)));
        Assert.Equal(DBNull.Value, await SqlAsync("SELECT last_used_at FROM api_keys WHERE id = @id", ("id", key.Id)) ?? DBNull.Value);
    }

    [Fact]
    public async Task An_expired_key_is_refused_from_its_expiry_on_and_the_rejection_is_audited_once()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var key = await CreateKeyAsync(org, owner, expiresAt: Fixture.Time.GetUtcNow().AddMinutes(10));

        Advance(TimeSpan.FromMinutes(10).TotalSeconds - 1);
        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync(Root(org), key.Key)).Status);
        Advance(1);
        AssertProblem(await GetWithKeyAsync(Root(org), key.Key), HttpStatusCode.Unauthorized, "invalid_api_key");
        AssertProblem(await GetWithKeyAsync(Root(org), key.Key), HttpStatusCode.Unauthorized, "invalid_api_key");

        Assert.Equal("expired", await SqlAsync(
            "SELECT string_agg(details, ';') FROM audit_log WHERE organization_id = @o AND action = 'api_key.rejected'", ("o", org)));
    }

    [Fact]
    public async Task Last_use_is_written_at_most_every_five_minutes()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var key = await CreateKeyAsync(org, owner);
        var start = Fixture.Time.GetUtcNow();
        async Task<DateTimeOffset?> LastUsedAsync() =>
            await SqlAsync("SELECT last_used_at FROM api_keys WHERE id = @id", ("id", key.Id)) is DateTime t ? new DateTimeOffset(t, TimeSpan.Zero) : null;

        await GetWithKeyAsync(Root(org), key.Key);
        Assert.Equal(start, await LastUsedAsync());
        Advance(299);
        await GetWithKeyAsync(Root(org), key.Key);
        Assert.Equal(start, await LastUsedAsync());
        Advance(1);
        await GetWithKeyAsync(Root(org), key.Key);
        Assert.Equal(start.AddMinutes(5), await LastUsedAsync());
    }

    [Fact]
    public async Task A_key_keeps_working_when_the_member_who_created_it_leaves()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var admin = await NewMemberAsync(org, owner, "Admin");
        var key = await CreateKeyAsync(org, admin);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Orgs}/{org}/members/me", admin)).Status);

        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync(Root(org), key.Key)).Status);
    }
}

[Collection(AccountsCollection.Name)]
public sealed class ApiKeyScopeTests(AccountsFixture fixture) : ApiKeysTest(fixture)
{
    [Fact]
    public async Task A_read_key_reads_monitors_but_cannot_change_them()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = Id(await CreateAsync(org, owner));
        var key = await CreateKeyAsync(org, owner, ["monitors:read"]);

        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync($"{Root(org)}/{monitor}", key.Key)).Status);
        AssertProblem(await WithKeyAsync(HttpMethod.Post, Root(org), key.Key, Valid()), HttpStatusCode.Forbidden, "insufficient_scope");
        AssertProblem(await WithKeyAsync(HttpMethod.Patch, $"{Root(org)}/{monitor}", key.Key, new { name = "x" }), HttpStatusCode.Forbidden, "insufficient_scope");
        AssertProblem(await WithKeyAsync(HttpMethod.Delete, $"{Root(org)}/{monitor}", key.Key), HttpStatusCode.Forbidden, "insufficient_scope");
        foreach (var action in new[] { "pause", "resume", "check-now" })
        {
            AssertProblem(await WithKeyAsync(HttpMethod.Post, $"{Root(org)}/{monitor}/{action}", key.Key), HttpStatusCode.Forbidden, "insufficient_scope");
        }

        AssertProblem(await GetWithKeyAsync($"{Root(org)}/{monitor}/results", key.Key), HttpStatusCode.Forbidden, "insufficient_scope");
        AssertProblem(await GetWithKeyAsync($"{Orgs}/{org}/incidents", key.Key), HttpStatusCode.Forbidden, "insufficient_scope");
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", org)));
    }

    [Fact]
    public async Task A_write_key_manages_monitors_and_the_audit_names_the_key()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await UseProPlanAsync(org);
        var key = await CreateKeyAsync(org, owner, ["monitors:write"]);

        var created = await WithKeyAsync(HttpMethod.Post, Root(org), key.Key, Valid());
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var monitor = created.Text("id");
        Advance(1);
        Assert.Equal(HttpStatusCode.OK, (await WithKeyAsync(HttpMethod.Patch, $"{Root(org)}/{monitor}", key.Key, new { name = "Renamed" })).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await WithKeyAsync(HttpMethod.Post, $"{Root(org)}/{monitor}/check-now", key.Key)).Status);
        Advance(60);
        Assert.Equal(HttpStatusCode.OK, (await WithKeyAsync(HttpMethod.Post, $"{Root(org)}/{monitor}/pause", key.Key)).Status);
        Advance(1);
        Assert.Equal(HttpStatusCode.OK, (await WithKeyAsync(HttpMethod.Post, $"{Root(org)}/{monitor}/resume", key.Key)).Status);
        Advance(1);
        Assert.Equal(HttpStatusCode.NoContent, (await WithKeyAsync(HttpMethod.Delete, $"{Root(org)}/{monitor}", key.Key)).Status);

        // Writing does not include reading.
        AssertProblem(await GetWithKeyAsync(Root(org), key.Key), HttpStatusCode.Forbidden, "insufficient_scope");
        Assert.Equal(
            $"monitor.created:{key.Id};monitor.updated:{key.Id};monitor.paused:{key.Id};monitor.resumed:{key.Id};monitor.deleted:{key.Id}",
            await SqlAsync(
                "SELECT string_agg(action || ':' || coalesce(api_key_id::text, 'user ' || user_id::text), ';' ORDER BY created_at, id) FROM audit_log WHERE organization_id = @o AND entity = 'monitor'",
                ("o", org)));
    }

    [Fact]
    public async Task Results_charts_and_incidents_need_their_own_scopes()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = Id(await CreateAsync(org, owner));
        var incident = await InsertIncidentAsync(org, monitor);
        var results = await CreateKeyAsync(org, owner, ["results:read"]);

        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync($"{Root(org)}/{monitor}/results", results.Key)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync($"{Root(org)}/{monitor}/stats", results.Key)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync($"{Root(org)}/{monitor}/chart?range=24h", results.Key)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync($"{Orgs}/{org}/chart-summary?range=24h", results.Key)).Status);
        AssertProblem(await GetWithKeyAsync(Root(org), results.Key), HttpStatusCode.Forbidden, "insufficient_scope");
        AssertProblem(await GetWithKeyAsync($"{Orgs}/{org}/incidents/{incident}", results.Key), HttpStatusCode.Forbidden, "insufficient_scope");

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Keys(org)}/{results.Id}", owner)).Status);
        var incidents = await CreateKeyAsync(org, owner, ["incidents:read"]);
        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync($"{Orgs}/{org}/incidents", incidents.Key)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetWithKeyAsync($"{Orgs}/{org}/incidents/{incident}", incidents.Key)).Status);
        AssertProblem(await GetWithKeyAsync($"{Root(org)}/{monitor}/results", incidents.Key), HttpStatusCode.Forbidden, "insufficient_scope");
    }

    /// <summary>Endpoints that never accept a key, whatever its scopes (docs/role-matrix.md).</summary>
    public static TheoryData<string, string> Never => new()
    {
        { "GET", "/api/v1/auth/me" },
        { "POST", "/api/v1/auth/logout-all" },
        { "GET", "/api/v1/organizations" },
        { "POST", "/api/v1/organizations" },
        { "GET", "{org}" },
        { "PATCH", "{org}" },
        { "DELETE", "{org}" },
        { "GET", "{org}/members" },
        { "GET", "{org}/invitations" },
        { "POST", "{org}/invitations" },
        { "GET", "{org}/api-keys" },
        { "POST", "{org}/api-keys" },
        { "GET", "{org}/channels" },
        { "POST", "{org}/channels" },
        { "GET", "{org}/status-pages" },
        { "POST", "{org}/status-pages" },
        { "GET", "{org}/monitors/{monitor}/channels" },
        { "PUT", "{org}/monitors/{monitor}/channels" },
        { "POST", "/api/v1/invitations/accept" },
    };

    [Theory]
    [MemberData(nameof(Never))]
    public async Task A_key_with_every_scope_is_refused_outside_the_allow_list(string method, string path)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = Id(await CreateAsync(org, owner));
        var key = await CreateKeyAsync(org, owner);
        var url = path.Replace("{org}", $"{Orgs}/{org}", StringComparison.Ordinal).Replace("{monitor}", monitor, StringComparison.Ordinal);

        var response = await WithKeyAsync(new HttpMethod(method), url, key.Key, method is "GET" or "DELETE" ? null : new { });

        AssertProblem(response, HttpStatusCode.Unauthorized, "api_key_not_accepted");
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM organizations WHERE id = @o", ("o", org)));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM api_keys WHERE organization_id = @o", ("o", org)));
    }
}

[Collection(AccountsCollection.Name)]
public sealed class ApiKeyIsolationTests(AccountsFixture fixture) : ApiKeysTest(fixture)
{
    [Fact]
    public async Task A_key_never_reaches_another_organization()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var key = await CreateKeyAsync(org, owner);
        var other = await NewUserAsync();
        var otherOrg = await NewOrganizationAsync(other);
        await UseProPlanAsync(otherOrg);
        var foreign = Id(await CreateAsync(otherOrg, other));
        var incident = await InsertIncidentAsync(otherOrg, foreign);

        // Through the other organization's routes: as if it did not exist.
        foreach (var path in new[]
        {
            Root(otherOrg), $"{Root(otherOrg)}/{foreign}", $"{Root(otherOrg)}/{foreign}/results", $"{Root(otherOrg)}/{foreign}/stats",
            $"{Root(otherOrg)}/{foreign}/chart?range=24h", $"{Orgs}/{otherOrg}/chart-summary?range=24h", $"{Orgs}/{otherOrg}/incidents",
            $"{Orgs}/{otherOrg}/incidents/{incident}",
        })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await GetWithKeyAsync(path, key.Key)).Status);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await WithKeyAsync(HttpMethod.Post, Root(otherOrg), key.Key, Valid())).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await WithKeyAsync(HttpMethod.Post, $"{Root(otherOrg)}/{foreign}/pause", key.Key)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await WithKeyAsync(HttpMethod.Delete, $"{Root(otherOrg)}/{foreign}", key.Key)).Status);

        // Through its own organization's routes with foreign ids: not found by the tenant filter.
        foreach (var path in new[] { $"{Root(org)}/{foreign}", $"{Root(org)}/{foreign}/results", $"{Orgs}/{org}/incidents/{incident}" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await GetWithKeyAsync(path, key.Key)).Status);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await WithKeyAsync(HttpMethod.Patch, $"{Root(org)}/{foreign}", key.Key, new { name = "x" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await WithKeyAsync(HttpMethod.Post, $"{Root(org)}/{foreign}/pause", key.Key)).Status);
        Assert.Equal(0, (await GetWithKeyAsync($"{Orgs}/{org}/incidents", key.Key)).Json.GetProperty("totalCount").GetInt32());

        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o AND NOT is_paused", ("o", otherOrg)));
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", org)));
    }

    [Fact]
    public async Task A_jwt_and_a_key_in_one_request_are_not_mixed()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var key = await CreateKeyAsync(org, owner, ["monitors:read"]);

        // The key in X-Api-Key wins; the user's token does not add the user's rights to the key.
        using var request = new HttpRequestMessage(HttpMethod.Post, Root(org)) { Content = JsonContent.Create(Valid()) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        request.Headers.Add("X-Api-Key", key.Key);
        using var response = await Fixture.Http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", org)));
    }
}
