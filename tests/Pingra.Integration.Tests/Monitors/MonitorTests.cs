using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Security;
using Pingra.Domain.Monitors;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Monitors;

public abstract class MonitorsTest(AccountsFixture fixture) : AccountsTest(fixture)
{
    protected static string Root(Guid org) => $"{Orgs}/{org}/monitors";

    protected static Dictionary<string, object?> Valid(string name = "API", string url = "https://example.com/health") =>
        new() { ["name"] = name, ["url"] = url, ["intervalSeconds"] = 300 };

    protected async Task<JsonElement> CreateAsync(Guid org, TestUser user, Dictionary<string, object?>? body = null)
    {
        var response = await PostAsync(Root(org), body ?? Valid(), user);
        Assert.True(response.Status == HttpStatusCode.Created, response.Body);
        return response.Json;
    }

    protected static string Id(JsonElement monitor) => monitor.GetProperty("id").GetString()!;

    protected Task UseProPlanAsync(Guid org) => SqlAsync(
        "UPDATE organizations SET plan_id = (SELECT id FROM plans WHERE name = 'Pro') WHERE id = @o", ("o", org));

    protected async Task<string> AuditAsync(Guid org) => (string?)await SqlAsync(
        "SELECT string_agg(action || coalesce('(' || details || ')', ''), ';' ORDER BY created_at, id) FROM audit_log WHERE organization_id = @o AND entity = 'monitor'",
        ("o", org)) ?? string.Empty;
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorCrudTests(AccountsFixture fixture) : MonitorsTest(fixture)
{
    private static object Full() => new
    {
        name = " Checkout ",
        url = "HTTPS://Example.COM:443/pay#x",
        method = "POST",
        headers = new object[]
        {
            new { name = "Accept", value = "application/json", isSecret = false },
            new { name = "Authorization", value = "Bearer change_me", isSecret = true },
        },
        body = "{\"ping\":true}",
        expectedStatus = " 301 , 200 - 204 ",
        maxResponseMs = 1500,
        bodyContains = "ok",
        intervalSeconds = 600,
        timeoutSeconds = 20,
        failureThreshold = 5,
        recoveryThreshold = 4,
    };

    [Fact]
    public async Task Create_with_everything()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);

        var created = await PostAsync(Root(org), Full(), owner);

        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal($"{Root(org)}/{created.Text("id")}", created.Headers.Location!.ToString());
        Assert.Equal(("Checkout", "https://example.com/pay", "POST"), (created.Text("name"), created.Text("url"), created.Text("method")));
        Assert.Equal("{\"ping\":true}", created.Text("body"));
        Assert.Equal("200-204,301", created.Text("expectedStatus"));
        Assert.Equal((1500, "ok"), (created.Json.GetProperty("maxResponseMs").GetInt32(), created.Text("bodyContains")));
        Assert.Equal((600, 20), (created.Json.GetProperty("intervalSeconds").GetInt32(), created.Json.GetProperty("timeoutSeconds").GetInt32()));
        Assert.Equal((5, 4), (created.Json.GetProperty("failureThreshold").GetInt32(), created.Json.GetProperty("recoveryThreshold").GetInt32()));
        Assert.Equal("Unknown", created.Text("state"));
        Assert.False(created.Json.GetProperty("isPaused").GetBoolean());
        Assert.Equal(JsonValueKind.Null, created.Json.GetProperty("lastCheckedAt").ValueKind);

        var read = await GetAsync($"{Root(org)}/{created.Text("id")}", owner);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Equal(created.Text("url"), read.Text("url"));
        Assert.Equal(created.Json.GetProperty("headers").GetRawText(), read.Json.GetProperty("headers").GetRawText());
    }

    [Fact]
    public async Task Create_with_defaults()
    {
        var owner = await NewUserAsync();
        var monitor = await CreateAsync(await NewOrganizationAsync(owner), owner);

        Assert.Equal(("GET", "200-299"), (monitor.GetProperty("method").GetString(), monitor.GetProperty("expectedStatus").GetString()));
        Assert.Equal(10, monitor.GetProperty("timeoutSeconds").GetInt32());
        Assert.Equal((3, 2), (monitor.GetProperty("failureThreshold").GetInt32(), monitor.GetProperty("recoveryThreshold").GetInt32()));
        Assert.Equal(0, monitor.GetProperty("headers").GetArrayLength());
        Assert.All(
            new[] { "body", "maxResponseMs", "bodyContains", "lastCheckedAt" },
            p => Assert.Equal(JsonValueKind.Null, monitor.GetProperty(p).ValueKind));
    }

    [Fact]
    public async Task The_response_has_exactly_the_documented_properties()
    {
        var owner = await NewUserAsync();
        var monitor = await CreateAsync(await NewOrganizationAsync(owner), owner);
        Assert.Equal(
            "body,bodyContains,createdAt,expectedStatus,failureThreshold,headers,id,intervalSeconds,isPaused,lastCheckedAt,lastErrorType,lastResponseMs,lastStatusCode,maxResponseMs,method,name,needsSecretReentry,openIncidentId,recoveryThreshold,state,timeoutSeconds,updatedAt,url",
            string.Join(',', monitor.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task A_new_monitor_is_due_and_has_no_lease()
    {
        var owner = await NewUserAsync();
        var monitor = await CreateAsync(await NewOrganizationAsync(owner), owner);
        Assert.Equal(
            1L,
            await SqlAsync(
                """
                SELECT count(*) FROM monitors WHERE id = @id AND next_run_at = created_at AND lease_owner IS NULL AND lease_until IS NULL
                  AND consecutive_failures = 0 AND consecutive_successes = 0 AND last_checked_at IS NULL AND state = 'Unknown'
                """,
                ("id", Guid.Parse(Id(monitor)))));
    }

    public static TheoryData<string, string, string, string> InvalidFields() => new()
    {
        { "name", "\" \"", "name", "required" },
        { "name", "null", "name", "required" },
        { "url", "null", "url", "required" },
        { "url", "\"nope\"", "url", "invalid_format" },
        { "url", "\"ftp://example.com\"", "url", "scheme_not_allowed" },
        { "url", "\"https://u:p@example.com\"", "url", "credentials_not_allowed" },
        { "method", "\"get\"", "method", "invalid_value" },
        { "method", "\"DELETE\"", "method", "invalid_value" },
        { "method", "\"1\"", "method", "invalid_value" },
        { "body", "\"x\"", "body", "not_allowed_for_method" },
        { "expectedStatus", "\"\"", "expectedStatus", "required" },
        { "expectedStatus", "\"2xx\"", "expectedStatus", "invalid_format" },
        { "expectedStatus", "\"200,200,200,200,200,200,200,200,200,200,200\"", "expectedStatus", "too_many_items" },
        { "maxResponseMs", "99", "maxResponseMs", "out_of_range" },
        { "intervalSeconds", "null", "intervalSeconds", "required" },
        { "intervalSeconds", "29", "intervalSeconds", "out_of_range" },
        { "intervalSeconds", "86401", "intervalSeconds", "out_of_range" },
        { "intervalSeconds", "299", "intervalSeconds", "interval_below_plan_minimum" },
        { "timeoutSeconds", "0", "timeoutSeconds", "out_of_range" },
        { "timeoutSeconds", "61", "timeoutSeconds", "out_of_range" },
        { "failureThreshold", "11", "failureThreshold", "out_of_range" },
        { "recoveryThreshold", "0", "recoveryThreshold", "out_of_range" },
        { "headers", "[{\"name\":\"a b\",\"value\":\"x\"}]", "headers[0].name", "invalid_name" },
        { "headers", "[{\"name\":\"Host\",\"value\":\"x\"}]", "headers[0].name", "forbidden_header" },
        { "headers", "[{\"name\":\"X\",\"value\":\"1\"},{\"name\":\"x\",\"value\":\"2\"}]", "headers[1].name", "duplicate_name" },
        { "headers", "[{\"name\":\"X\",\"value\":\"a\\r\\nb\"}]", "headers[0].value", "invalid_value" },
        { "headers", "[{\"name\":\"X\"}]", "headers[0].value", "required" },
        { "headers", "[{\"name\":\"X\",\"isSecret\":true}]", "headers[0].value", "secret_header_value_required" },
        { "headers", "[{\"name\":\"X\",\"value\":\"\",\"isSecret\":true}]", "headers[0].value", "secret_header_value_required" },
        { "headers", "[null]", "headers[0].name", "required" },
    };

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task Invalid_fields_have_stable_codes_when_creating(string property, string json, string field, string code)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var body = Valid();
        body[property] = JsonDocument.Parse(json).RootElement;

        AssertField(await PostAsync(Root(org), body, owner), field, code);

        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", org)));
    }

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task Invalid_fields_have_stable_codes_when_updating_and_change_nothing(
        string property, string json, string field, string code)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = await CreateAsync(org, owner);
        const string Row = "SELECT m::text FROM monitors m WHERE id = @id";
        var before = await SqlAsync(Row, ("id", Guid.Parse(Id(monitor))));

        // A valid change next to the invalid one must not be applied either.
        var body = new Dictionary<string, object?> { ["bodyContains"] = "changed", [property] = JsonDocument.Parse(json).RootElement };
        AssertField(await PatchAsync($"{Root(org)}/{Id(monitor)}", body, owner), field, code);

        Assert.Equal(before, await SqlAsync(Row, ("id", Guid.Parse(Id(monitor)))));
        Assert.Equal("monitor.created", await AuditAsync(org));
    }

    [Fact]
    public async Task Head_with_an_expected_text_is_refused()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        AssertField(
            await PostAsync(Root(org), new Dictionary<string, object?>(Valid()) { ["method"] = "HEAD", ["bodyContains"] = "ok" }, owner),
            "bodyContains",
            "body_contains_not_allowed_for_head");
        var monitor = (await PostAsync(Root(org), Full(), owner)).Json;
        AssertField(
            await PatchAsync($"{Root(org)}/{Id(monitor)}", new { method = "HEAD" }, owner), "bodyContains", "body_contains_not_allowed_for_head");
    }

    [Fact]
    public async Task Limits_of_headers_and_lengths()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);

        async Task Expect(string property, object value, string field, string code)
        {
            var body = Valid();
            body[property] = value;
            AssertField(await PostAsync(Root(org), body, owner), field, code);
        }

        await Expect("headers", Enumerable.Range(0, 21).Select(i => new { name = $"X-{i}", value = "v" }), "headers", "too_many");
        await Expect("headers", new[] { new { name = "X", value = new string('v', 1025) } }, "headers[0].value", "too_long");
        await Expect("url", "https://example.com/" + new string('a', 2048), "url", "too_long");
        await Expect("name", new string('n', 101), "name", "too_long");
        await Expect("bodyContains", new string('b', 201), "bodyContains", "too_long");

        var body = Valid();
        body["method"] = "POST";
        body["body"] = new string('b', 10_241);
        AssertField(await PostAsync(Root(org), body, owner), "body", "too_long");

        body["body"] = new string('b', 10_240);
        body["headers"] = Enumerable.Range(0, 20).Select(i => new { name = $"X-{i}", value = new string('v', 1024) });
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(Root(org), body, owner)).Status);
    }

    [Fact]
    public async Task All_invalid_fields_are_reported_together()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var response = await PostAsync(
            Root(org), new { name = "", url = "x", intervalSeconds = 60, timeoutSeconds = 0, headers = new[] { new { name = "Host" } } }, owner);
        Assert.Equal(
            ["headers[0].name", "intervalSeconds", "name", "timeoutSeconds", "url"],
            response.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("{\"name\":\"New\"}")]
    [InlineData("{\"url\":\"https://example.com/other\"}")]
    [InlineData("{\"method\":\"HEAD\",\"body\":null,\"bodyContains\":null}")]
    [InlineData("{\"headers\":[]}")]
    [InlineData("{\"body\":\"new\"}")]
    [InlineData("{\"body\":null}")]
    [InlineData("{\"expectedStatus\":\"200\"}")]
    [InlineData("{\"maxResponseMs\":500}")]
    [InlineData("{\"maxResponseMs\":null}")]
    [InlineData("{\"bodyContains\":\"new\"}")]
    [InlineData("{\"bodyContains\":null}")]
    [InlineData("{\"intervalSeconds\":900}")]
    [InlineData("{\"timeoutSeconds\":30}")]
    [InlineData("{\"failureThreshold\":1}")]
    [InlineData("{\"recoveryThreshold\":1}")]
    [InlineData("{}")]
    public async Task A_partial_update_changes_exactly_what_was_sent(string json)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var before = (await PostAsync(Root(org), Full(), owner)).Json;
        var changes = JsonDocument.Parse(json).RootElement;

        var after = (await PatchAsync($"{Root(org)}/{Id(before)}", changes, owner)).Json;

        foreach (var property in before.EnumerateObject().Where(p => p.Name is not "updatedAt" and not "createdAt"))
        {
            var expected = changes.TryGetProperty(property.Name, out var changed) ? changed : property.Value;
            Assert.Equal((property.Name, expected.GetRawText()), (property.Name, after.GetProperty(property.Name).GetRawText()));
        }

    }

    [Fact]
    public async Task Changing_the_method_drops_a_stored_body_but_refuses_one_that_is_sent()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = (await PostAsync(Root(org), Full(), owner)).Json;
        var path = $"{Root(org)}/{Id(monitor)}";

        AssertField(await PatchAsync(path, new { method = "GET", body = "x" }, owner), "body", "not_allowed_for_method");

        var changed = await PatchAsync(path, new { method = "GET" }, owner);
        Assert.Equal(JsonValueKind.Null, changed.Json.GetProperty("body").ValueKind);
    }

    [Theory]
    [InlineData("headers")]
    [InlineData("expectedStatus")]
    [InlineData("method")]
    [InlineData("timeoutSeconds")]
    [InlineData("failureThreshold")]
    public async Task Null_for_a_required_property_is_refused_and_headers_are_cleared(string property)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = await CreateAsync(org, owner);
        var response = await PatchAsync($"{Root(org)}/{Id(monitor)}", new Dictionary<string, object?> { [property] = null }, owner);

        if (property == "headers")
        {
            Assert.Equal(0, response.Json.GetProperty("headers").GetArrayLength());
        }
        else
        {
            AssertField(response, property, property == "method" ? "invalid_value" : "required");
        }
    }

    [Fact]
    public async Task The_timeout_must_fit_the_interval_also_across_updates()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await UseProPlanAsync(org);
        var monitor = await CreateAsync(org, owner, new(Valid()) { ["timeoutSeconds"] = 60 });
        var path = $"{Root(org)}/{Id(monitor)}";

        AssertField(await PatchAsync(path, new { intervalSeconds = 30 }, owner), "timeoutSeconds", "exceeds_interval");
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(path, new { intervalSeconds = 30, timeoutSeconds = 30 }, owner)).Status);
    }

    [Fact]
    public async Task Delete_removes_it_and_a_second_delete_is_404()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var path = $"{Root(org)}/{Id(await CreateAsync(org, owner))}";

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(path, owner)).Status);

        AssertProblem(await GetAsync(path, owner), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await DeleteAsync(path, owner), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await PatchAsync(path, new { name = "x" }, owner), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await PostAsync(path + "/pause", user: owner), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await PostAsync(path + "/resume", user: owner), HttpStatusCode.NotFound, "monitor_not_found");
    }

    [Fact]
    public async Task Pause_and_resume_are_idempotent_and_resume_makes_it_due()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = await CreateAsync(org, owner);
        var path = $"{Root(org)}/{Id(monitor)}";

        var paused = await PostAsync(path + "/pause", user: owner);
        var again = await PostAsync(path + "/pause", user: owner);
        Assert.True(paused.Json.GetProperty("isPaused").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, again.Status);

        Advance(60);
        var resumed = await PostAsync(path + "/resume", user: owner);
        await PostAsync(path + "/resume", user: owner);
        Assert.False(resumed.Json.GetProperty("isPaused").GetBoolean());
        Assert.Equal("monitor.created;monitor.paused;monitor.resumed", await AuditAsync(org));
        Assert.True((bool)(await SqlAsync(
            "SELECT next_run_at > created_at + interval '50 seconds' FROM monitors WHERE id = @id", ("id", Guid.Parse(Id(monitor)))))!);
    }

    [Fact]
    public async Task The_audit_names_what_changed_but_no_values()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = (await PostAsync(Root(org), Full(), owner)).Json;
        var path = $"{Root(org)}/{Id(monitor)}";
        await PatchAsync(path, new { name = "New", headers = new[] { new { name = "X-Token", value = "topsecret", isSecret = true } } }, owner);
        await PatchAsync(path, new { }, owner);
        await PostAsync(path + "/pause", user: owner);
        await PostAsync(path + "/resume", user: owner);
        await DeleteAsync(path, owner);

        Assert.Equal(
            "monitor.created;monitor.updated(name, headers);monitor.paused;monitor.resumed;monitor.deleted", await AuditAsync(org));
        var all = (string)(await SqlAsync("SELECT string_agg(a::text, ';') FROM audit_log a WHERE organization_id = @o", ("o", org)))!;
        Assert.All(
            new[] { "topsecret", "X-Token", "Bearer", "example.com", "ping" },
            s => Assert.DoesNotContain(s, all, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Deleting_the_organization_removes_its_monitors()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var other = await NewOrganizationAsync(owner);
        await CreateAsync(org, owner);
        await CreateAsync(other, owner);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Orgs}/{org}", owner)).Status);

        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", org)));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", other)));
    }

    [Fact]
    public async Task The_indexes_of_the_specification_exist()
    {
        var due = (string)(await SqlAsync("SELECT indexdef FROM pg_indexes WHERE indexname = 'ix_monitors_due'"))!;
        Assert.Contains("(next_run_at)", due, StringComparison.Ordinal);
        Assert.Contains("WHERE (NOT is_paused)", due, StringComparison.Ordinal);
        Assert.NotNull(await SqlAsync("SELECT 1 FROM pg_indexes WHERE indexname = 'ix_monitors_organization_id'"));
    }
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorListTests(AccountsFixture fixture) : MonitorsTest(fixture)
{
    private async Task<(TestUser Owner, Guid Org)> SeedAsync()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await UseProPlanAsync(org);
        foreach (var (name, url) in new[]
        {
            ("Checkout", "https://shop.example/pay"), ("Blog", "https://blog.example/"), ("API 100%", "https://api.example/v1_health"), ("API_dev", "https://dev.example/"),
        })
        {
            await CreateAsync(org, owner, Valid(name, url));
        }

        return (owner, org);
    }

    private async Task<string> NamesAsync(Guid org, TestUser user, string query)
    {
        var response = await GetAsync(Root(org) + query, user);
        Assert.True(response.Status == HttpStatusCode.OK, response.Body);
        return string.Join(',', response.Json.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Lists_by_name_with_a_summary()
    {
        var (owner, org) = await SeedAsync();
        var list = await GetAsync(Root(org), owner);
        Assert.Equal(4, list.Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(
            ["id", "intervalSeconds", "isPaused", "lastCheckedAt", "lastErrorType", "lastResponseMs", "lastStatusCode", "method", "name", "needsSecretReentry", "openIncidentId", "state", "url"],
            list.Json.GetProperty("items")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            "{\"limit\":50,\"total\":4,\"paused\":0,\"unknown\":4,\"up\":0,\"down\":0,\"needsSecretReentry\":0}", list.Json.GetProperty("summary").GetRawText());
    }

    [Theory]
    [InlineData("checkout", "Checkout")]
    [InlineData("SHOP.example", "Checkout")]
    [InlineData("example", "4")]
    [InlineData("100%", "API 100%")]
    [InlineData("%", "API 100%")]
    [InlineData("_", "2")]
    [InlineData("v1_health", "API 100%")]
    [InlineData("\\", "")]
    [InlineData("nothing", "")]
    [InlineData("' OR 1=1 --", "")]
    [InlineData("  blog ", "Blog")]
    public async Task Search_finds_text_in_name_and_url_literally(string search, string expected)
    {
        var (owner, org) = await SeedAsync();
        var names = await NamesAsync(org, owner, $"?search={Uri.EscapeDataString(search)}");
        if (expected.Length == 1 && char.IsAsciiDigit(expected[0]))
        {
            Assert.Equal(expected, names.Split(',').Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            Assert.Equal(expected, names);
        }
    }

    [Fact]
    public async Task Filters_combine_and_do_not_change_the_summary()
    {
        var (owner, org) = await SeedAsync();
        var id = (string)(await SqlAsync("SELECT id::text FROM monitors WHERE organization_id = @o AND name = 'Blog'", ("o", org)))!;
        await PostAsync($"{Root(org)}/{id}/pause", user: owner);
        await SqlAsync("UPDATE monitors SET state = 'Down' WHERE organization_id = @o AND name = 'Checkout'", ("o", org));
        await SqlAsync("UPDATE monitors SET state = 'Up' WHERE organization_id = @o AND name = 'Blog'", ("o", org));

        Assert.Equal("Blog", await NamesAsync(org, owner, "?isPaused=true"));
        Assert.Equal("Checkout", await NamesAsync(org, owner, "?state=Down"));
        Assert.Equal("", await NamesAsync(org, owner, "?state=Down&isPaused=true"));
        Assert.Equal("Blog", await NamesAsync(org, owner, "?state=Up&isPaused=true&search=blog"));
        Assert.Equal(3, (await NamesAsync(org, owner, "?isPaused=false")).Split(',').Length);

        var list = await GetAsync($"{Root(org)}?state=Down", owner);
        Assert.Equal(1, list.Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(
            "{\"limit\":50,\"total\":4,\"paused\":1,\"unknown\":2,\"up\":1,\"down\":1,\"needsSecretReentry\":0}", list.Json.GetProperty("summary").GetRawText());
    }

    [Fact]
    public async Task Pages_cover_everything_once()
    {
        var (owner, org) = await SeedAsync();
        var pages = new List<string>();
        for (var page = 1; page <= 3; page++)
        {
            pages.Add(await NamesAsync(org, owner, $"?page={page}&pageSize=2"));
        }

        Assert.Equal(4, string.Join(',', pages.Where(p => p.Length > 0)).Split(',').Distinct().Count());
        Assert.Equal("", pages[2]);
    }

    [Fact]
    public async Task Invalid_parameters_have_codes()
    {
        var (owner, org) = await SeedAsync();
        AssertField(await GetAsync($"{Root(org)}?state=up", owner), "state", "invalid_value");
        AssertField(await GetAsync($"{Root(org)}?state=1", owner), "state", "invalid_value");
        AssertField(await GetAsync($"{Root(org)}?pageSize=101", owner), "pageSize", "out_of_range");
        AssertField(await GetAsync($"{Root(org)}?search={new string('a', 201)}", owner), "search", "too_long");
        AssertField(await GetAsync($"{Root(org)}?search=%00", owner), "search", "invalid_format");
        AssertProblem(await GetAsync($"{Root(org)}?isPaused=maybe", owner), HttpStatusCode.BadRequest, "malformed_request");
    }
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorPlanTests(AccountsFixture fixture) : MonitorsTest(fixture)
{
    [Fact]
    public async Task The_plan_limit_is_refused_with_limit_and_usage()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        for (var i = 0; i < 5; i++)
        {
            await CreateAsync(org, owner);
        }

        var refused = await PostAsync(Root(org), Valid(), owner);

        AssertProblem(refused, HttpStatusCode.Forbidden, "plan_limit_reached");
        Assert.Equal((5, 5), (refused.Json.GetProperty("limit").GetInt32(), refused.Json.GetProperty("usage").GetInt32()));
        Assert.Equal(5L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", org)));
    }

    [Fact]
    public async Task Paused_monitors_count_and_deleting_makes_room()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var ids = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(Id(await CreateAsync(org, owner)));
        }

        await PostAsync($"{Root(org)}/{ids[0]}/pause", user: owner);
        AssertProblem(await PostAsync(Root(org), Valid(), owner), HttpStatusCode.Forbidden, "plan_limit_reached");

        await DeleteAsync($"{Root(org)}/{ids[0]}", owner);
        await CreateAsync(org, owner);
    }

    [Fact]
    public async Task Other_organizations_do_not_count()
    {
        var owner = await NewUserAsync();
        var full = await NewOrganizationAsync(owner);
        for (var i = 0; i < 5; i++)
        {
            await CreateAsync(full, owner);
        }

        await CreateAsync(await NewOrganizationAsync(owner), owner);
    }

    [Fact]
    public async Task Parallel_creations_at_limit_minus_one_have_exactly_one_success()
    {
        for (var round = 0; round < 4; round++)
        {
            var owner = await NewUserAsync();
            var org = await NewOrganizationAsync(owner);
            for (var i = 0; i < 4; i++)
            {
                await CreateAsync(org, owner);
            }

            var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostAsync(Root(org), Valid(), owner)));

            Assert.Single(responses, r => r.Status == HttpStatusCode.Created);
            Assert.All(
                responses.Where(r => r.Status != HttpStatusCode.Created),
                r => AssertProblem(r, HttpStatusCode.Forbidden, "plan_limit_reached"));
            Assert.Equal(5L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", org)));
        }
    }

    [Fact]
    public async Task The_interval_minimum_depends_on_the_plan()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var body = Valid();
        body["intervalSeconds"] = 30;
        body["timeoutSeconds"] = 5;
        AssertField(await PostAsync(Root(org), body, owner), "intervalSeconds", "interval_below_plan_minimum");

        await UseProPlanAsync(org);
        await CreateAsync(org, owner, body);
    }

    [Fact]
    public async Task After_a_downgrade_an_old_interval_stays_but_cannot_be_chosen_again()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await UseProPlanAsync(org);
        var monitor = await CreateAsync(org, owner, new(Valid()) { ["intervalSeconds"] = 60 });
        var path = $"{Root(org)}/{Id(monitor)}";
        await SqlAsync("UPDATE organizations SET plan_id = (SELECT id FROM plans WHERE name = 'Free') WHERE id = @o", ("o", org));

        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(path, new { name = "New", intervalSeconds = 60, timeoutSeconds = 20 }, owner)).Status);
        AssertField(await PatchAsync(path, new { intervalSeconds = 90 }, owner), "intervalSeconds", "interval_below_plan_minimum");
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(path, new { intervalSeconds = 300 }, owner)).Status);
        AssertField(await PatchAsync(path, new { intervalSeconds = 60 }, owner), "intervalSeconds", "interval_below_plan_minimum");
    }
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorSecretTests(AccountsFixture fixture) : MonitorsTest(fixture)
{
    private const string Secret = "Bearer change_me-topsecret-1";

    private static object Header(string name, string? value, bool isSecret) => new { name, value, isSecret };

    private async Task<(TestUser Owner, string Path)> SeedAsync(params object[] headers)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = await CreateAsync(org, owner, new(Valid()) { ["headers"] = headers });
        return (owner, $"{Root(org)}/{Id(monitor)}");
    }

    private async Task<string> RawAsync(string path) => (string)(await SqlAsync(
        "SELECT headers::text FROM monitors WHERE id = @id", ("id", Guid.Parse(path.Split('/')[^1]))))!;

    /// <summary>What the worker of phase 3 will read.</summary>
    private async Task<string> StoredAsync(string path, string name)
    {
        using var headers = JsonDocument.Parse(await RawAsync(path));
        var row = headers.RootElement.EnumerateArray().Single(h => h.GetProperty("name").GetString() == name);
        Assert.True(row.GetProperty("secret").GetBoolean());
        return Fixture.Factory.Services.GetRequiredService<ISecretProtector>()
            .Unprotect(new ProtectedValue(row.GetProperty("value").GetString()!));
    }

    [Fact]
    public async Task A_secret_value_is_encrypted_at_rest_and_masked_in_every_response()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var created = await PostAsync(
            Root(org), new Dictionary<string, object?>(Valid()) { ["headers"] = new[] { Header("Authorization", Secret, true), Header("Accept", "text/plain", false) } }, owner);
        var path = $"{Root(org)}/{created.Text("id")}";

        foreach (var response in new[]
        {
            created,
            await GetAsync(path, owner),
            await PatchAsync(path, new { name = "New" }, owner),
            await PostAsync(path + "/pause", user: owner),
            await PostAsync(path + "/resume", user: owner),
            await GetAsync(Root(org), owner),
        })
        {
            Assert.DoesNotContain("topsecret", response.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("v1:", response.Body, StringComparison.Ordinal);
        }

        Assert.Equal(
            "[{\"name\":\"Authorization\",\"isSecret\":true,\"hasValue\":true,\"value\":null},{\"name\":\"Accept\",\"isSecret\":false,\"hasValue\":true,\"value\":\"text/plain\"}]",
            created.Json.GetProperty("headers").GetRawText());

        // The raw row: the plain header is readable (so the query looks at the right place). The one protected value is taken out
        // and checked by decrypting it; the rest holds the secret neither in plain text nor as plain base64.
        var row = (string)(await SqlAsync("SELECT m::text FROM monitors m WHERE id = @id", ("id", Guid.Parse(created.Text("id")))))!;
        var (rest, protectedValues) = Ciphertexts.TakeOut(row);
        Assert.Contains("text/plain", rest, StringComparison.Ordinal);
        Assert.Single(protectedValues);
        Assert.DoesNotContain("topsecret", rest, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String("topsecret"u8)[..8], rest, StringComparison.Ordinal);
        Assert.Equal(Secret, await StoredAsync(path, "Authorization"));
    }

    [Fact]
    public async Task The_same_secret_is_stored_differently_every_time()
    {
        var (_, path) = await SeedAsync(Header("A", Secret, true), Header("B", Secret, true));
        using var rows = JsonDocument.Parse(await RawAsync(path));
        Assert.Equal(2, rows.RootElement.EnumerateArray().Select(h => h.GetProperty("value").GetString()).Distinct().Count());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task A_secret_header_without_a_value_keeps_the_stored_one(string? value)
    {
        var (owner, path) = await SeedAsync(Header("Authorization", Secret, true));
        var before = await RawAsync(path);

        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(path, new { headers = new[] { Header("Authorization", value, true) } }, owner)).Status);

        Assert.Equal(before, await RawAsync(path));
    }

    [Fact]
    public async Task The_kept_header_may_be_written_differently_and_moved()
    {
        var (owner, path) = await SeedAsync(Header("authorization", Secret, true));
        var response = await PatchAsync(
            path, new { headers = new[] { Header("Accept", "a", false), Header("Authorization", null, true) } }, owner);
        Assert.Equal("Authorization", response.Json.GetProperty("headers")[1].GetProperty("name").GetString());
        Assert.Equal(Secret, await StoredAsync(path, "Authorization"));
    }

    [Fact]
    public async Task A_new_value_replaces_the_stored_one()
    {
        var (owner, path) = await SeedAsync(Header("Authorization", Secret, true));
        await PatchAsync(path, new { headers = new[] { Header("Authorization", "change_me-second", true) } }, owner);
        Assert.Equal("change_me-second", await StoredAsync(path, "Authorization"));
    }

    [Fact]
    public async Task A_renamed_or_new_secret_header_needs_a_value()
    {
        var (owner, path) = await SeedAsync(Header("Authorization", Secret, true));
        AssertField(
            await PatchAsync(path, new { headers = new[] { Header("X-Other", null, true) } }, owner),
            "headers[0].value",
            "secret_header_value_required");
        Assert.Equal(Secret, await StoredAsync(path, "Authorization"));
    }

    [Fact]
    public async Task Making_a_plain_header_secret_needs_the_value()
    {
        var (owner, path) = await SeedAsync(Header("X", "visible", false));
        AssertField(
            await PatchAsync(path, new { headers = new[] { Header("X", null, true) } }, owner), "headers[0].value", "secret_header_value_required");
        await PatchAsync(path, new { headers = new[] { Header("X", "hidden", true) } }, owner);
        Assert.Equal("hidden", await StoredAsync(path, "X"));
    }

    [Fact]
    public async Task Making_a_secret_header_plain_needs_the_value_and_never_reveals_the_stored_one()
    {
        var (owner, path) = await SeedAsync(Header("Authorization", Secret, true));

        var refused = await PatchAsync(path, new { headers = new[] { Header("Authorization", null, false) } }, owner);
        AssertField(refused, "headers[0].value", "required");
        Assert.DoesNotContain("topsecret", refused.Body, StringComparison.Ordinal);

        var changed = await PatchAsync(path, new { headers = new[] { Header("Authorization", "public", false) } }, owner);
        Assert.Equal("public", changed.Json.GetProperty("headers")[0].GetProperty("value").GetString());
    }

    [Fact]
    public async Task Without_headers_in_the_request_everything_is_kept_and_an_empty_list_removes_it()
    {
        var (owner, path) = await SeedAsync(Header("Authorization", Secret, true));
        await PatchAsync(path, new { name = "New" }, owner);
        Assert.Equal(Secret, await StoredAsync(path, "Authorization"));

        await PatchAsync(path, new { headers = Array.Empty<object>() }, owner);
        Assert.Equal("[]", await RawAsync(path));
    }

    [Theory]
    [InlineData("https://example.com/other?x=1", true)]
    [InlineData("HTTPS://EXAMPLE.com:443/health", true)]
    [InlineData("http://example.com/health", false)]
    [InlineData("https://example.com:8443/health", false)]
    [InlineData("https://evil.example/health", false)]
    public async Task A_stored_secret_stays_with_its_origin(string url, bool sameOrigin)
    {
        var (owner, path) = await SeedAsync(Header("Accept", "a", false), Header("Authorization", Secret, true));
        var before = await SqlAsync("SELECT m::text FROM monitors m WHERE id = @id", ("id", Guid.Parse(path.Split('/')[^1])));
        var kept = new[] { Header("Accept", "a", false), Header("Authorization", null, true) };

        foreach (var body in new object[] { new { url }, new { url, headers = kept } })
        {
            var response = await PatchAsync(path, body, owner);
            if (sameOrigin)
            {
                Assert.Equal(HttpStatusCode.OK, response.Status);
                Assert.Equal(Secret, await StoredAsync(path, "Authorization"));
            }
            else
            {
                AssertField(response, "headers[1].value", "secret_header_value_required");
                Assert.Equal(before, await SqlAsync("SELECT m::text FROM monitors m WHERE id = @id", ("id", Guid.Parse(path.Split('/')[^1]))));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_secret_that_is_omitted_with_a_new_origin_is_deleted_from_the_database(bool clearsTheList)
    {
        var (owner, path) = await SeedAsync(Header("Accept", "a", false), Header("Authorization", Secret, true));
        Assert.Contains("v1:", await RawAsync(path), StringComparison.Ordinal);
        var headers = clearsTheList ? [] : new[] { Header("Accept", "a", false) };

        var response = await PatchAsync(path, new { url = "https://example.org/", headers }, owner);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var row = (string)(await SqlAsync("SELECT m::text FROM monitors m WHERE id = @id", ("id", Guid.Parse(path.Split('/')[^1]))))!;
        Assert.Contains("example.org", row, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", row, StringComparison.Ordinal);
        Assert.DoesNotContain("v1:", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_origin_is_saved_with_the_secret_that_was_entered_again()
    {
        var (owner, path) = await SeedAsync(Header("Authorization", Secret, true));

        var response = await PatchAsync(
            path, new { url = "https://example.org/", headers = new[] { Header("Authorization", "change_me-again", true) } }, owner);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("https://example.org/", response.Text("url"));
        Assert.Equal("change_me-again", await StoredAsync(path, "Authorization"));
    }

    [Fact]
    public async Task Header_values_bodies_and_urls_do_not_reach_the_logs()
    {
        var sink = new CapturingSink();
        await using var factory = Fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:MinimumLevel:Default"] = "Verbose",
                ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = "Verbose",
                ["Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore"] = "Verbose",
            }));
            builder.ConfigureServices(services => services.AddSingleton<Serilog.Core.ILogEventSink>(sink));
        });
        using var http = factory.CreateClient();
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        http.DefaultRequestHeaders.Authorization = new("Bearer", owner.AccessToken);

        async Task SendTo(HttpMethod method, string path, object body)
        {
            using var request = new HttpRequestMessage(method, path) { Content = System.Net.Http.Json.JsonContent.Create(body) };
            (await http.SendAsync(request, Ct)).Dispose();
        }

        object Body(string name) => new
        {
            name,
            url = "https://example.com/leak-url",
            method = "POST",
            body = "leak-body",
            intervalSeconds = 300,
            headers = new[] { Header("X-Secret", "leak-secret", true), Header("X-Plain", "leak-plain", false) },
        };
        await SendTo(HttpMethod.Post, Root(org), Body("ok"));
        await SendTo(HttpMethod.Post, Root(org), Body(""));
        var id = (string)(await SqlAsync("SELECT id::text FROM monitors WHERE organization_id = @o", ("o", org)))!;
        await SendTo(HttpMethod.Patch, $"{Root(org)}/{id}", Body("changed"));
        await SendTo(HttpMethod.Post, $"{Root(org)}/{id}/pause", new { });
        // Not valid JSON for the property: the parse error must not quote it either.
        await SendTo(HttpMethod.Post, Root(org), new { name = "x", body = new[] { "leak-type" } });

        var log = sink.Text;
        Assert.Contains("INSERT INTO monitors", log, StringComparison.Ordinal); // the capture really sees everything
        Assert.All(
            new[] { "leak-secret", "leak-plain", "leak-body", "leak-url", "leak-type" },
            s => Assert.DoesNotContain(s, log, StringComparison.Ordinal));
    }

    [Fact]
    public void Inputs_and_outputs_do_not_print_their_values()
    {
        var header = new Application.Monitors.MonitorHeaderInput("X", "leak", true);
        Application.Common.Optional<string> optional = "leak";
        Assert.All(
            new object[] { header, optional, new Application.Monitors.MonitorHeaderDto("X", false, true, "leak") },
            o => Assert.DoesNotContain("leak", o.ToString(), StringComparison.Ordinal));
    }
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorRoleTests(AccountsFixture fixture) : MonitorsTest(fixture)
{
    [Theory]
    [InlineData("Owner", true)]
    [InlineData("Admin", true)]
    [InlineData("Member", true)]
    [InlineData("Viewer", false)]
    public async Task Everybody_reads_and_viewers_cannot_write(string role, bool writes)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var user = role == "Owner" ? owner : await NewMemberAsync(org, owner, role);
        var path = $"{Root(org)}/{Id(await CreateAsync(org, owner))}";

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(Root(org), user)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(path, user)).Status);

        var responses = new[]
        {
            (await PostAsync(Root(org), Valid(), user), HttpStatusCode.Created),
            (await PatchAsync(path, new { name = "New" }, user), HttpStatusCode.OK),
            (await PostAsync(path + "/pause", user: user), HttpStatusCode.OK),
            (await PostAsync(path + "/resume", user: user), HttpStatusCode.OK),
            (await DeleteAsync(path, user), HttpStatusCode.NoContent),
        };
        Assert.All(responses, r =>
        {
            if (writes)
            {
                Assert.Equal(r.Item2, r.Item1.Status);
            }
            else
            {
                AssertProblem(r.Item1, HttpStatusCode.Forbidden, "forbidden");
            }
        });
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM monitors WHERE organization_id = @o", ("o", org)));
    }

    [Fact]
    public async Task A_role_change_applies_to_the_next_request()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var user = await NewMemberAsync(org, owner, "Member");
        await CreateAsync(org, user);

        await PatchAsync($"{Orgs}/{org}/members/{user.Id}", new { role = "Viewer" }, owner);

        AssertProblem(await PostAsync(Root(org), Valid(), user), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task A_monitor_of_another_organization_is_404_through_the_own_one_and_stays_untouched()
    {
        var victim = await NewUserAsync();
        var victimOrg = await NewOrganizationAsync(victim);
        var id = Id(await CreateAsync(victimOrg, victim));
        var attacker = await NewUserAsync();
        var path = $"{Root(await NewOrganizationAsync(attacker))}/{id}";
        const string Row = "SELECT m::text FROM monitors m WHERE id = @id";
        var before = await SqlAsync(Row, ("id", Guid.Parse(id)));

        Assert.All(
            new[]
            {
                await GetAsync(path, attacker),
                await PatchAsync(path, new { name = "Hacked" }, attacker),
                await PostAsync(path + "/pause", user: attacker),
                await PostAsync(path + "/resume", user: attacker),
                await DeleteAsync(path, attacker),
            },
            r => AssertProblem(r, HttpStatusCode.NotFound, "monitor_not_found"));

        Assert.Equal(before, await SqlAsync(Row, ("id", Guid.Parse(id))));
    }

    [Fact]
    public async Task Lists_and_counts_contain_only_the_own_monitors()
    {
        var other = await NewUserAsync();
        await CreateAsync(await NewOrganizationAsync(other), other, Valid("Foreign"));
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await CreateAsync(org, owner, Valid("Own"));

        var list = await GetAsync($"{Root(org)}?pageSize=100", owner);

        Assert.Equal(1, list.Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, list.Json.GetProperty("summary").GetProperty("total").GetInt32());
        Assert.DoesNotContain("Foreign", list.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ids_that_are_no_uuid_are_not_found()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        AssertProblem(await GetAsync($"{Root(org)}/new", owner), HttpStatusCode.NotFound, "not_found");
    }
}

/// <summary>Everything that is logged, with all properties and exceptions.</summary>
internal sealed class CapturingSink : Serilog.Core.ILogEventSink
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

    public string Text => string.Join('\n', _lines);

    public void Emit(Serilog.Events.LogEvent logEvent)
    {
        _lines.Enqueue(logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture));
        _lines.Enqueue(string.Join(' ', logEvent.Properties.Select(p => $"{p.Key}={p.Value}")));
        _lines.Enqueue(logEvent.Exception?.ToString() ?? string.Empty);
    }
}
