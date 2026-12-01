using System.Net;
using System.Text.Json;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Monitors;

public abstract class ResultsTest(AccountsFixture fixture) : MonitorsTest(fixture)
{
    protected Task AddResultAsync(
        Guid org, string monitor, double minutesAgo, int? ms = 100, string? error = null, int? status = 200) => SqlAsync(
        """
        INSERT INTO check_results (monitor_id, organization_id, checked_at, success, status_code, response_ms, error_type, error_message, worker_id)
        VALUES (@m, @o, @t, @e::text IS NULL, @s::int, @r::int, @e::text, CASE WHEN @e::text IS NULL THEN NULL ELSE 'A short text.' END, 'worker-1')
        """,
        ("m", Guid.Parse(monitor)),
        ("o", org),
        ("t", Fixture.Time.GetUtcNow().AddMinutes(-minutesAgo)),
        ("e", (object?)error ?? DBNull.Value),
        ("s", (object?)status ?? DBNull.Value),
        ("r", (object?)ms ?? DBNull.Value));

    protected async Task<(TestUser Owner, Guid Org, string Id, string Path)> SeedAsync()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var id = Id(await CreateAsync(org, owner));
        return (owner, org, id, $"{Root(org)}/{id}");
    }
}

[Collection(AccountsCollection.Name)]
public sealed class CheckResultListTests(AccountsFixture fixture) : ResultsTest(fixture)
{
    [Fact]
    public async Task Lists_the_newest_first_with_exactly_the_documented_properties()
    {
        var (owner, org, id, path) = await SeedAsync();
        await AddResultAsync(org, id, 10);
        await AddResultAsync(org, id, 5, null, "Timeout", null);

        var list = await GetAsync($"{path}/results", owner);

        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Equal((2, 1, 20), (list.Json.GetProperty("totalCount").GetInt32(), list.Json.GetProperty("page").GetInt32(), list.Json.GetProperty("pageSize").GetInt32()));
        var items = list.Json.GetProperty("items");
        Assert.Equal(
            "checkedAt,errorMessage,errorType,id,responseMs,statusCode,success",
            string.Join(',', items[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));
        Assert.Equal((false, "Timeout", "A short text."), (items[0].GetProperty("success").GetBoolean(), items[0].GetProperty("errorType").GetString(), items[0].GetProperty("errorMessage").GetString()));
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("statusCode").ValueKind);
        Assert.Equal((true, 200, 100), (items[1].GetProperty("success").GetBoolean(), items[1].GetProperty("statusCode").GetInt32(), items[1].GetProperty("responseMs").GetInt32()));
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("errorType").ValueKind);
        Assert.DoesNotContain("worker-1", list.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pages_and_times_limit_the_list()
    {
        var (owner, org, id, path) = await SeedAsync();
        for (var i = 1; i <= 5; i++)
        {
            await AddResultAsync(org, id, i * 10, i);
        }

        async Task<string> Times(string query) => string.Join(',', (await GetAsync($"{path}/results{query}", owner)).Json
            .GetProperty("items").EnumerateArray().Select(r => r.GetProperty("responseMs").GetInt32()));
        string Ago(double minutes) => Uri.EscapeDataString(Fixture.Time.GetUtcNow().AddMinutes(-minutes).ToString("O"));

        Assert.Equal("1,2,3,4,5", await Times(""));
        Assert.Equal("1,2", await Times("?pageSize=2"));
        Assert.Equal("5", await Times("?pageSize=2&page=3"));
        Assert.Equal("1,2", await Times($"?from={Ago(25)}"));
        Assert.Equal("3,4,5", await Times($"?to={Ago(25)}"));
        Assert.Equal("2,3", await Times($"?from={Ago(35)}&to={Ago(15)}"));
    }

    [Fact]
    public async Task From_is_included_to_is_not_and_offsets_are_understood()
    {
        var (owner, org, id, path) = await SeedAsync();
        await SqlAsync(
            "INSERT INTO check_results (monitor_id, organization_id, checked_at, success, worker_id) VALUES (@m, @o, '2026-11-01T12:00:00Z', true, 'w')",
            ("m", Guid.Parse(id)),
            ("o", org));
        async Task<int> Count(string query) => (await GetAsync($"{path}/results?{query}", owner)).Json.GetProperty("totalCount").GetInt32();

        Assert.Equal(1, await Count("from=2026-11-01T12:00:00Z"));
        Assert.Equal(0, await Count("to=2026-11-01T12:00:00Z"));
        Assert.Equal(1, await Count("from=2026-11-01T14:00:00%2B02:00"));
        Assert.Equal(0, await Count("from=2026-11-01T14:00:01%2B02:00"));
    }

    [Fact]
    public async Task Invalid_parameters_have_codes()
    {
        var (owner, _, _, path) = await SeedAsync();
        AssertField(await GetAsync($"{path}/results?pageSize=101", owner), "pageSize", "out_of_range");
        AssertField(await GetAsync($"{path}/results?page=0", owner), "page", "out_of_range");
        AssertField(await GetAsync($"{path}/results?from=2026-11-02T00:00:00Z&to=2026-11-01T00:00:00Z", owner), "from", "out_of_range");
        AssertProblem(await GetAsync($"{path}/results?from=yesterday", owner), HttpStatusCode.BadRequest, "malformed_request");
    }
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorStatsTests(AccountsFixture fixture) : ResultsTest(fixture)
{
    [Fact]
    public async Task Calculates_from_the_results_of_the_range()
    {
        var (owner, org, id, path) = await SeedAsync();
        await AddResultAsync(org, id, 5, 100);
        await AddResultAsync(org, id, 6, 300);
        await AddResultAsync(org, id, 7, null, "Timeout", null);
        await AddResultAsync(org, id, 8, null, "InternalError", null);
        await AddResultAsync(org, id, 9, null, "ConfigurationError", null);
        await AddResultAsync(org, id, 120, 1000);
        await AddResultAsync(org, id, 25 * 60, 5000);

        var hour = (await GetAsync($"{path}/stats?range=1h", owner)).Json;
        Assert.Equal((3, 1), (hour.GetProperty("total").GetInt32(), hour.GetProperty("failures").GetInt32()));
        Assert.Equal((66.67, 200.0), (hour.GetProperty("uptimePercent").GetDouble(), hour.GetProperty("averageMs").GetDouble()));
        Assert.Equal((100, 300, 300), (hour.GetProperty("minMs").GetInt32(), hour.GetProperty("maxMs").GetInt32(), hour.GetProperty("p95Ms").GetInt32()));
        Assert.Equal("1h", hour.GetProperty("range").GetString());
        Assert.Equal(60, (hour.GetProperty("to").GetDateTimeOffset() - hour.GetProperty("from").GetDateTimeOffset()).TotalMinutes, 3);

        var day = (await GetAsync($"{path}/stats?range=24h", owner)).Json;
        Assert.Equal((4, 1000), (day.GetProperty("total").GetInt32(), day.GetProperty("maxMs").GetInt32()));
        Assert.Equal("24h", (await GetAsync($"{path}/stats", owner)).Json.GetProperty("range").GetString());
    }

    [Fact]
    public async Task Without_results_the_figures_are_null()
    {
        var (owner, _, _, path) = await SeedAsync();
        var stats = (await GetAsync($"{path}/stats?range=1h", owner)).Json;
        Assert.Equal(
            "averageMs,failures,from,maxMs,minMs,p95Ms,range,to,total,uptimePercent",
            string.Join(',', stats.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));
        Assert.Equal(0, stats.GetProperty("total").GetInt32());
        Assert.All(
            new[] { "uptimePercent", "averageMs", "minMs", "maxMs", "p95Ms" },
            p => Assert.Equal(JsonValueKind.Null, stats.GetProperty(p).ValueKind));
    }

    [Theory]
    [InlineData("7d")]
    [InlineData("30d")]
    [InlineData("1H")]
    [InlineData("nonsense")]
    public async Task Other_ranges_are_not_supported_yet(string range)
    {
        var (owner, _, _, path) = await SeedAsync();
        AssertProblem(await GetAsync($"{path}/stats?range={range}", owner), HttpStatusCode.BadRequest, "range_not_supported_yet");
    }
}

[Collection(AccountsCollection.Name)]
public sealed class CheckNowTests(AccountsFixture fixture) : ResultsTest(fixture)
{
    private async Task LaterAsync(string id) =>
        await SqlAsync("UPDATE monitors SET next_run_at = now() + interval '1 day' WHERE id = @id", ("id", Guid.Parse(id)));

    private async Task<bool> IsDueAsync(string id) => (bool)(await SqlAsync(
        "SELECT next_run_at <= @now FROM monitors WHERE id = @id", ("id", Guid.Parse(id)), ("now", Fixture.Time.GetUtcNow().AddSeconds(1))))!;

    [Fact]
    public async Task Makes_the_monitor_due()
    {
        var (owner, _, id, path) = await SeedAsync();
        await LaterAsync(id);
        var response = await PostAsync($"{path}/check-now", user: owner);
        Assert.Equal((HttpStatusCode.Accepted, id), (response.Status, response.Text("id")));
        Assert.True(await IsDueAsync(id));
    }

    [Fact]
    public async Task Only_once_in_ten_seconds_for_each_monitor()
    {
        var (owner, org, id, path) = await SeedAsync();
        var other = $"{Root(org)}/{Id(await CreateAsync(org, owner))}";
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync($"{path}/check-now", user: owner)).Status);
        await LaterAsync(id);

        Advance(9);
        AssertProblem(await PostAsync($"{path}/check-now", user: owner), HttpStatusCode.Conflict, "check_now_too_soon");
        Assert.False(await IsDueAsync(id));
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync($"{other}/check-now", user: owner)).Status);

        Advance(1.5);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync($"{path}/check-now", user: owner)).Status);
    }

    [Fact]
    public async Task Of_parallel_requests_exactly_one_counts()
    {
        var (owner, _, _, path) = await SeedAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => PostAsync($"{path}/check-now", user: owner)));
        Assert.Single(responses, r => r.Status == HttpStatusCode.Accepted);
        Assert.All(responses.Where(r => r.Status != HttpStatusCode.Accepted), r => AssertProblem(r, HttpStatusCode.Conflict, "check_now_too_soon"));
    }

    [Fact]
    public async Task A_paused_monitor_is_refused()
    {
        var (owner, _, id, path) = await SeedAsync();
        await PostAsync($"{path}/pause", user: owner);
        await LaterAsync(id);
        AssertProblem(await PostAsync($"{path}/check-now", user: owner), HttpStatusCode.Conflict, "monitor_paused");
        Assert.False(await IsDueAsync(id));
    }

    [Fact]
    public async Task Is_not_an_edit()
    {
        var (owner, org, _, path) = await SeedAsync();
        var before = (await GetAsync(path, owner)).Body;
        await PostAsync($"{path}/check-now", user: owner);
        Assert.Equal(before, (await GetAsync(path, owner)).Body);
        Assert.Equal("monitor.created", await AuditAsync(org));
    }
}

[Collection(AccountsCollection.Name)]
public sealed class MonitorResultAccessTests(AccountsFixture fixture) : ResultsTest(fixture)
{
    [Theory]
    [InlineData("Owner", true)]
    [InlineData("Admin", true)]
    [InlineData("Member", true)]
    [InlineData("Viewer", false)]
    public async Task Everybody_reads_and_viewers_cannot_request_checks(string role, bool writes)
    {
        var (owner, org, id, path) = await SeedAsync();
        await AddResultAsync(org, id, 1);
        var user = role == "Owner" ? owner : await NewMemberAsync(org, owner, role);

        Assert.Equal(1, (await GetAsync($"{path}/results", user)).Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, (await GetAsync($"{path}/stats?range=1h", user)).Json.GetProperty("total").GetInt32());
        var request = await PostAsync($"{path}/check-now", user: user);
        if (writes)
        {
            Assert.Equal(HttpStatusCode.Accepted, request.Status);
        }
        else
        {
            AssertProblem(request, HttpStatusCode.Forbidden, "forbidden");
        }
    }

    [Fact]
    public async Task Results_of_another_organization_are_not_reachable_through_the_own_one()
    {
        var victim = await SeedAsync();
        await AddResultAsync(victim.Org, victim.Id, 1);
        var attacker = await NewUserAsync();
        var path = $"{Root(await NewOrganizationAsync(attacker))}/{victim.Id}";

        AssertProblem(await GetAsync($"{path}/results", attacker), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await GetAsync($"{path}/stats?range=1h", attacker), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await PostAsync($"{path}/check-now", user: attacker), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await GetAsync($"{victim.Path}/results", attacker), HttpStatusCode.NotFound, "not_found");
    }

    /// <summary>A row that carries the wrong organization must not be shown, although the monitor is the own one.</summary>
    [Fact]
    public async Task Rows_of_another_organization_are_never_returned()
    {
        var mine = await SeedAsync();
        var other = await SeedAsync();
        await AddResultAsync(mine.Org, mine.Id, 1, 100);
        await AddResultAsync(other.Org, mine.Id, 2, 999);

        var list = await GetAsync($"{mine.Path}/results", mine.Owner);
        Assert.Equal(1, list.Json.GetProperty("totalCount").GetInt32());
        // Not a search in the text: the digits of a time can contain anything.
        Assert.Equal(100, list.Json.GetProperty("items")[0].GetProperty("responseMs").GetInt32());
        Assert.Equal(100, (await GetAsync($"{mine.Path}/stats?range=1h", mine.Owner)).Json.GetProperty("maxMs").GetInt32());
    }

    [Fact]
    public async Task Results_of_another_monitor_are_not_mixed_in()
    {
        var (owner, org, id, path) = await SeedAsync();
        var other = Id(await CreateAsync(org, owner));
        await AddResultAsync(org, id, 1, 100);
        await AddResultAsync(org, other, 1, 999);
        Assert.Equal(1, (await GetAsync($"{path}/results", owner)).Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(100, (await GetAsync($"{path}/stats?range=1h", owner)).Json.GetProperty("maxMs").GetInt32());
    }

    [Fact]
    public async Task The_monitor_shows_its_last_check()
    {
        var (owner, org, id, path) = await SeedAsync();
        await SqlAsync(
            "UPDATE monitors SET last_checked_at = now(), last_status_code = 503, last_response_ms = 42, last_error_type = 'UnexpectedStatus' WHERE id = @id",
            ("id", Guid.Parse(id)));
        foreach (var monitor in new[]
        {
            (await GetAsync(path, owner)).Json,
            (await GetAsync(Root(org), owner)).Json.GetProperty("items")[0],
        })
        {
            Assert.Equal((503, 42, "UnexpectedStatus"), (monitor.GetProperty("lastStatusCode").GetInt32(), monitor.GetProperty("lastResponseMs").GetInt32(), monitor.GetProperty("lastErrorType").GetString()));
            Assert.Equal(JsonValueKind.String, monitor.GetProperty("lastCheckedAt").ValueKind);
        }
    }
}
