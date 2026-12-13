using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Pingra.Infrastructure.Requests;
using Pingra.Integration.Tests.Checks;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Requests;

/// <summary>
/// The endpoints of the request runner (ADR 0023): who may use them, what is sent and refused, what the history keeps, the limits,
/// the audit, the logs, and turning a request into a monitor. Refusals are checked by their specific code.
/// </summary>
[Collection(RunnerCollection.Name)]
public sealed class RequestRunnerApiTests(RunnerFixture fixture) : AccountsTest(fixture), IAsyncLifetime
{
    // Assembled, so that no value looks like a real secret to the secret check.
    private static readonly string[] _secrets = ["q-" + "s3cr3t", "h-" + "s3cr3t", "b-" + "s3cr3t", "a-" + "s3cr3t", "c-" + "s3cr3t"];

    private const string Field = "pass" + "word";

    private TestServer _target = null!;

    private static string Runner(Guid org) => $"{Orgs}/{org}/requests";

    public async ValueTask InitializeAsync() => _target = await TestServer.StartAsync(async context =>
    {
        if (context.Request.Path == "/redirect")
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = $"http://other.test:{context.Request.Host.Port}/landed";
            return;
        }

        context.Response.StatusCode = 201;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync("""{"created":true}""");
    });

    public async ValueTask DisposeAsync() => await _target.DisposeAsync();

    private string Target(string path = "/items") => $"http://localhost:{_target.Port}{path}";

    private object WithSecrets() => new
    {
        method = "POST",
        url = Target("/items?token=" + _secrets[0] + "&page=2"),
        headers = new object[] { new { name = "X-Api-Key", value = _secrets[1] }, new { name = "Accept", value = "application/json" } },
        body = new { type = "json", content = $$"""{"user":"ann","{{Field}}":"{{_secrets[2]}}"}""" },
        auth = new { type = "bearer", token = _secrets[3] },
    };

    private static object Get(string url) => new { method = "GET", url };

    private Task<ApiResponse> RunAsync(Guid org, object input, TestUser user) => PostAsync($"{Runner(org)}/run", input, user);

    private async Task<(TestUser Owner, Guid Org)> NewOwnerAsync()
    {
        var owner = await NewUserAsync();
        return (owner, await NewOrganizationAsync(owner));
    }

    /// <summary>A plan of its own, so that limits can be small without touching Free or Pro.</summary>
    private async Task UsePlanAsync(Guid org, int perMinute = 60, int perDay = 1000, int history = 200, int monitors = 5)
    {
        var plan = Guid.CreateVersion7();
        await SqlAsync(
            """
            INSERT INTO plans (id, name, max_monitors, min_interval_seconds, raw_retention_days, max_channels, max_api_keys, max_status_pages,
                               api_requests_per_minute, request_runs_per_minute, request_runs_per_day, request_history_size)
            VALUES (@id, @name, @monitors, 300, 7, 1, 1, 1, 60, @minute, @day, @history);
            UPDATE organizations SET plan_id = @id WHERE id = @org;
            """,
            ("id", plan), ("name", $"T{plan:N}"[..20]), ("monitors", monitors), ("minute", perMinute), ("day", perDay), ("history", history), ("org", org));
    }

    private async Task<string> RowTextAsync(Guid org) =>
        (string)(await SqlAsync("SELECT coalesce(string_agg(r::text, ' '), '') FROM request_runs r WHERE organization_id = @o", ("o", org)))!;

    // ---- who

    public static TheoryData<string, string> Endpoints => new()
    {
        { "POST", "/run" },
        { "GET", "/history" },
        { "GET", $"/history/{Guid.Empty}" },
        { "DELETE", $"/history/{Guid.Empty}" },
        { "DELETE", "/history" },
        { "POST", "/monitor" },
    };

    private Task<ApiResponse> CallAsync(string method, Guid org, string path, string? token) =>
        SendAsync(new HttpMethod(method), Runner(org) + path, method == "POST" ? Get(Target()) : null, token);

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Anonymous_callers_get_401(string method, string path)
    {
        var (_, org) = await NewOwnerAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(method, org, path, null)).Status);
        Assert.Empty(_target.Requests);
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task A_viewer_gets_403_and_nothing_is_sent(string method, string path)
    {
        var (owner, org) = await NewOwnerAsync();
        var viewer = await NewMemberAsync(org, owner, "Viewer");
        AssertProblem(await CallAsync(method, org, path, viewer.AccessToken), HttpStatusCode.Forbidden, "forbidden");
        Assert.Empty(_target.Requests);
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Somebody_of_another_organization_gets_404(string method, string path)
    {
        var (_, org) = await NewOwnerAsync();
        var (stranger, _) = await NewOwnerAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(method, org, path, stranger.AccessToken)).Status);
        Assert.Empty(_target.Requests);
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task An_api_key_is_refused_with_401_whatever_its_scopes(string method, string path)
    {
        var (owner, org) = await NewOwnerAsync();
        var created = await PostAsync(
            $"{Orgs}/{org}/api-keys", new { name = "CI", scopes = new[] { "monitors:read", "monitors:write", "results:read", "incidents:read" } }, owner);
        Assert.Equal(HttpStatusCode.Created, created.Status);

        AssertProblem(await CallAsync(method, org, path, created.Text("key")), HttpStatusCode.Unauthorized, "api_key_not_accepted");
        Assert.Empty(_target.Requests);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Admin")]
    [InlineData("Member")]
    public async Task Owners_admins_and_members_run_requests(string role)
    {
        var (owner, org) = await NewOwnerAsync();
        var user = role == "Owner" ? owner : await NewMemberAsync(org, owner, role);

        var response = await RunAsync(org, Get(Target()), user);

        Assert.True(response.Status == HttpStatusCode.OK, response.Body);
        var result = response.Json.GetProperty("result");
        Assert.Equal(201, result.GetProperty("statusCode").GetInt32());
        Assert.Equal("""{"created":true}""", result.GetProperty("body").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("error").ValueKind);
        Assert.NotEqual(Guid.Empty, response.Json.GetProperty("historyId").GetGuid());
    }

    // ---- what is sent

    [Fact]
    public async Task The_credentials_of_the_caller_are_never_sent_to_the_target()
    {
        var (owner, org) = await NewOwnerAsync();

        var response = await SendAsync(HttpMethod.Post, $"{Runner(org)}/run", Get(Target()), owner.AccessToken, owner.Cookie, client: true);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var received = Assert.Single(_target.Requests);
        Assert.All(new[] { "Authorization", "Cookie", "X-Api-Key", "X-Pingra-Client" }, h => Assert.False(received.Headers.ContainsKey(h), h));
        Assert.DoesNotContain(owner.AccessToken, string.Join(' ', received.Headers.Values), StringComparison.Ordinal);
        Assert.Equal("Pingra/1.0", received.Headers["User-Agent"]);
    }

    [Theory]
    [InlineData("http://internal.test:{port}/", "blocked_address")]
    [InlineData("http://127.0.0.1:{port}/", "blocked_address")]
    [InlineData("http://169.254.169.254/latest/meta-data/", "blocked_address")]
    [InlineData("http://public.test:6379/", "blocked_port")]
    [InlineData("http://nowhere.test/", "dns_failed")]
    public async Task A_refused_target_is_a_result_with_its_specific_code(string url, string code)
    {
        var (owner, org) = await NewOwnerAsync();

        var response = await RunAsync(org, Get(url.Replace("{port}", _target.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)), owner);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        var result = response.Json.GetProperty("result");
        Assert.Equal(code, result.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("statusCode").ValueKind);
        Assert.Empty(_target.Requests);
    }

    [Fact]
    public async Task Redirect_hops_are_reported()
    {
        var (owner, org) = await NewOwnerAsync();
        var result = (await RunAsync(org, Get(Target("/redirect")), owner)).Json.GetProperty("result");
        var hop = Assert.Single(result.GetProperty("redirects").EnumerateArray());
        Assert.Equal((302, $"http://other.test:{_target.Port}/landed"), (hop.GetProperty("statusCode").GetInt32(), hop.GetProperty("location").GetString()));
    }

    [Fact]
    public async Task Invalid_requests_are_refused_with_field_codes_and_nothing_is_sent()
    {
        var (owner, org) = await NewOwnerAsync();
        AssertField(await RunAsync(org, new { method = "GET", url = Target(), headers = new[] { new { name = "Host", value = "x" } } }, owner), "headers[0].name", "forbidden_header");
        AssertField(await RunAsync(org, new { method = "GET", url = Target(), headers = new[] { new { name = "X-Forwarded-For", value = "1.2.3.4" } } }, owner), "headers[0].name", "forbidden_header");
        AssertField(await RunAsync(org, Get("file:///etc/passwd"), owner), "url", "scheme_not_allowed");
        AssertField(await RunAsync(org, new { method = "TRACE", url = Target() }, owner), "method", "invalid_value");
        AssertField(
            await RunAsync(org, new { method = "POST", url = Target(), body = new { type = "text", content = new string('a', RunnerFixture.MaxRequestBodyBytes + 1) } }, owner),
            "body",
            "too_long");
        AssertField(
            await RunAsync(org, new { method = "GET", url = Target(), headers = Enumerable.Range(0, 31).Select(i => new { name = $"X-{i}", value = "v" }) }, owner),
            "headers",
            "too_many");
        Assert.Empty(_target.Requests);
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM request_runs WHERE organization_id = @o", ("o", org)));
    }

    // ---- history, audit and logs keep no secrets

    [Fact]
    public async Task The_history_keeps_the_request_without_secret_values_and_the_target_got_them()
    {
        var (owner, org) = await NewOwnerAsync();

        var run = await RunAsync(org, WithSecrets(), owner);
        Assert.Equal(HttpStatusCode.OK, run.Status);

        var received = Assert.Single(_target.Requests);
        Assert.Equal(("Bearer " + _secrets[3], _secrets[1]), (received.Headers["Authorization"], received.Headers["X-Api-Key"]));
        Assert.Contains(_secrets[0], received.Path, StringComparison.Ordinal);
        Assert.Contains(_secrets[2], received.Body, StringComparison.Ordinal);

        var stored = await GetAsync($"{Runner(org)}/history/{run.Json.GetProperty("historyId").GetGuid()}", owner);
        Assert.Equal(HttpStatusCode.OK, stored.Status);
        Assert.Equal(Target("/items?token=***&page=2"), stored.Text("url"));
        Assert.Equal(
            [("X-Api-Key", (string?)null, false), ("Accept", "application/json", true), ("Authorization", null, false)],
            stored.Json.GetProperty("headers").EnumerateArray().Select(h => (h.GetProperty("name").GetString()!, h.GetProperty("value").GetString(), h.GetProperty("valueStored").GetBoolean())));
        Assert.Equal("""{"user":"ann","password":"***"}""", stored.Text("body"));
        Assert.Equal(("POST", 201), (stored.Text("method"), stored.Json.GetProperty("statusCode").GetInt32()));

        var everything = stored.Body + await RowTextAsync(org) + ((RunnerFixture)Fixture).Logs.Everything()
            + await SqlAsync("SELECT string_agg(coalesce(details, ''), ' ') FROM audit_log WHERE organization_id = @o", ("o", org));
        Assert.All(_secrets.Take(4), secret => Assert.DoesNotContain(secret, everything, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_run_is_audited_with_method_host_outcome_and_time_only()
    {
        var (owner, org) = await NewOwnerAsync();
        await RunAsync(org, WithSecrets(), owner);
        await RunAsync(org, Get("http://internal.test/"), owner);

        var details = ((string)(await SqlAsync(
            "SELECT string_agg(details, '|') FROM audit_log WHERE organization_id = @o AND action = 'request.ran' AND user_id = @u",
            ("o", org),
            ("u", owner.Id)))!).Split('|');
        Assert.Equal(2, details.Length);
        Assert.Contains(details, d => System.Text.RegularExpressions.Regex.IsMatch(d, $"^POST localhost:{_target.Port} 201 \\d+ ms$"));
        Assert.Contains(details, d => System.Text.RegularExpressions.Regex.IsMatch(d, "^GET internal.test blocked_address \\d+ ms$"));
        Assert.All(details, d => Assert.DoesNotContain("/items", d, StringComparison.Ordinal));
    }

    /// <summary>
    /// Cancel in the browser: the client goes away while the target is still answering. The token of the request must reach the
    /// outbound call, so the target sees its connection closed long before the time limit of the runner (20 s here). The run is
    /// not a success: it is recorded as cancelled, in the history and in the audit, because the target did get the request, and
    /// cancelling must not hide that.
    /// </summary>
    [Fact]
    public async Task A_run_that_the_client_aborts_stops_the_outbound_request_and_is_recorded_as_cancelled()
    {
        var (owner, org) = await NewOwnerAsync();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closedAtTarget = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var slow = await TestServer.StartAsync(async context =>
        {
            arrived.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                closedAtTarget.TrySetResult();
            }
        });

        using var browser = new CancellationTokenSource();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Runner(org)}/run")
        {
            Content = JsonContent.Create(Get($"http://localhost:{slow.Port}/slow")),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.AccessToken);
        var sending = fixture.Http.SendAsync(request, browser.Token);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await browser.CancelAsync();

        // First, and well within RequestRunner:Timeout: the abort ended the outbound request, not the time limit. (The in-memory
        // client may return only when the server is done, so waiting for it first would hide a token that does not arrive.)
        await closedAtTarget.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);

        var row = await EventuallyAsync(async () => (string?)await SqlAsync(
            "SELECT coalesce(status_code::text, 'null') || ' ' || coalesce(error_code, 'null') FROM request_runs WHERE organization_id = @o",
            ("o", org)));
        Assert.Equal("null cancelled", row);
        var audit = (string?)await SqlAsync(
            "SELECT details FROM audit_log WHERE organization_id = @o AND action = 'request.ran'", ("o", org));
        Assert.Matches($"^GET localhost:{slow.Port} cancelled \\d+ ms$", audit);
    }

    /// <summary>The server finishes an aborted run after the client has gone; this waits for it, at most 5 seconds.</summary>
    private async Task<T> EventuallyAsync<T>(Func<Task<T?>> read)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            if (await read() is { } value)
            {
                return value;
            }

            Assert.True(DateTime.UtcNow < deadline, "Nothing was recorded within 5 seconds.");
            await Task.Delay(50, Ct);
        }
    }

    [Fact]
    public async Task The_history_lists_newest_first_and_can_be_deleted_one_by_one_or_all()
    {
        var (owner, org) = await NewOwnerAsync();
        var member = await NewMemberAsync(org, owner, "Member");
        var first = (await RunAsync(org, Get(Target("/one")), owner)).Json.GetProperty("historyId").GetGuid();
        Advance(1); // ids and times of the same millisecond have no order
        var second = (await RunAsync(org, Get(Target("/two")), member)).Json.GetProperty("historyId").GetGuid();

        var list = await GetAsync($"{Runner(org)}/history", member);
        Assert.Equal([second, first], list.Json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(2, list.Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(owner.Id, list.Json.GetProperty("items")[1].GetProperty("userId").GetGuid());

        // A member deletes their own run; the owner deletes any run and clears the rest.
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Runner(org)}/history/{second}", member)).Status);
        AssertProblem(await GetAsync($"{Runner(org)}/history/{second}", member), HttpStatusCode.NotFound, "request_run_not_found");
        var third = (await RunAsync(org, Get(Target("/three")), member)).Json.GetProperty("historyId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Runner(org)}/history/{third}", owner)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Runner(org)}/history", owner)).Status);
        Assert.Equal(0, (await GetAsync($"{Runner(org)}/history", owner)).Json.GetProperty("totalCount").GetInt32());
        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM audit_log WHERE organization_id = @o AND action = 'request_run.deleted'", ("o", org)));
        Assert.Equal("1", await SqlAsync("SELECT details FROM audit_log WHERE organization_id = @o AND action = 'request_history.cleared'", ("o", org)));
    }

    [Fact]
    public async Task A_member_cannot_delete_the_runs_of_others_or_clear_the_history()
    {
        var (owner, org) = await NewOwnerAsync();
        var member = await NewMemberAsync(org, owner, "Member");
        var other = await NewMemberAsync(org, owner, "Member");
        var ofOwner = (await RunAsync(org, Get(Target()), owner)).Json.GetProperty("historyId").GetGuid();
        var ofOther = (await RunAsync(org, Get(Target()), other)).Json.GetProperty("historyId").GetGuid();

        AssertProblem(await DeleteAsync($"{Runner(org)}/history/{ofOwner}", member), HttpStatusCode.Forbidden, "forbidden");
        AssertProblem(await DeleteAsync($"{Runner(org)}/history/{ofOther}", member), HttpStatusCode.Forbidden, "forbidden");
        AssertProblem(await DeleteAsync($"{Runner(org)}/history", member), HttpStatusCode.Forbidden, "forbidden");

        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM request_runs WHERE organization_id = @o", ("o", org)));
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM audit_log WHERE organization_id = @o AND action IN ('request_run.deleted', 'request_history.cleared')", ("o", org)));
    }

    [Fact]
    public async Task An_admin_deletes_the_runs_of_others_and_clears_the_history()
    {
        var (owner, org) = await NewOwnerAsync();
        var admin = await NewMemberAsync(org, owner, "Admin");
        var member = await NewMemberAsync(org, owner, "Member");
        var ofMember = (await RunAsync(org, Get(Target()), member)).Json.GetProperty("historyId").GetGuid();
        await RunAsync(org, Get(Target()), owner);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Runner(org)}/history/{ofMember}", admin)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Runner(org)}/history", admin)).Status);
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM request_runs WHERE organization_id = @o", ("o", org)));
    }

    [Fact]
    public async Task The_history_of_one_organization_is_invisible_to_another()
    {
        var (ownerA, orgA) = await NewOwnerAsync();
        var (ownerB, orgB) = await NewOwnerAsync();
        var run = (await RunAsync(orgA, Get(Target()), ownerA)).Json.GetProperty("historyId").GetGuid();
        await RunAsync(orgB, Get(Target()), ownerB);

        // The id of A through the route of B: the same answer as an id that does not exist.
        AssertProblem(await GetAsync($"{Runner(orgB)}/history/{run}", ownerB), HttpStatusCode.NotFound, "request_run_not_found");
        AssertProblem(await DeleteAsync($"{Runner(orgB)}/history/{run}", ownerB), HttpStatusCode.NotFound, "request_run_not_found");
        AssertProblem(
            await PostAsync($"{Runner(orgB)}/monitor", new { historyId = run, name = "Stolen", intervalSeconds = 300 }, ownerB),
            HttpStatusCode.NotFound,
            "request_run_not_found");
        Assert.DoesNotContain(
            run, (await GetAsync($"{Runner(orgB)}/history", ownerB)).Json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Runner(orgB)}/history", ownerB)).Status);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Runner(orgA)}/history/{run}", ownerA)).Status);
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM request_runs WHERE organization_id = @o", ("o", orgA)));
    }

    [Fact]
    public async Task The_history_keeps_only_the_newest_runs_of_the_plan()
    {
        var (owner, org) = await NewOwnerAsync();
        await UsePlanAsync(org, history: 3);
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add((await RunAsync(org, Get(Target($"/{i}")), owner)).Json.GetProperty("historyId").GetGuid());
            Advance(1);
        }

        var kept = (await GetAsync($"{Runner(org)}/history", owner)).Json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid());
        Assert.Equal([ids[4], ids[3], ids[2]], kept);
    }

    // ---- limits

    [Fact]
    public async Task An_organization_is_limited_by_its_plan_and_a_refused_run_sends_and_stores_nothing()
    {
        var (owner, org) = await NewOwnerAsync();
        await UsePlanAsync(org, perMinute: 2);

        Assert.Equal(HttpStatusCode.OK, (await RunAsync(org, Get(Target()), owner)).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(org, Get(Target()), owner)).Status);
        var refused = await RunAsync(org, Get(Target()), owner);

        AssertProblem(refused, (HttpStatusCode)429, "rate_limited");
        Assert.InRange(int.Parse(refused.Headers.RetryAfter!.ToString(), System.Globalization.CultureInfo.InvariantCulture), 1, 30);
        Assert.Equal(2, _target.Requests.Count);
        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM request_runs WHERE organization_id = @o", ("o", org)));
        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM audit_log WHERE organization_id = @o AND action = 'request.ran'", ("o", org)));

        // Another member of the same organization shares its limit.
        var member = await NewMemberAsync(org, owner, "Member");
        AssertProblem(await RunAsync(org, Get(Target()), member), (HttpStatusCode)429, "rate_limited");
    }

    [Fact]
    public async Task A_member_is_limited_across_organizations()
    {
        var (owner, first) = await NewOwnerAsync();
        var second = await NewOrganizationAsync(owner);
        for (var i = 0; i < RunnerFixture.UserRunsPerMinute; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await RunAsync(i % 2 == 0 ? first : second, Get(Target()), owner)).Status);
        }

        AssertProblem(await RunAsync(second, Get(Target()), owner), (HttpStatusCode)429, "rate_limited");
        var (other, third) = await NewOwnerAsync();
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(third, Get(Target()), other)).Status);
    }

    [Fact]
    public async Task Runs_are_counted_by_outcome()
    {
        using var collector = new MetricCollector<long>(
            Fixture.Factory.Services.GetRequiredService<IMeterFactory>(), RequestRunnerMetrics.MeterName, "pingra.request_runner.runs");
        var (owner, org) = await NewOwnerAsync();

        await RunAsync(org, Get(Target()), owner);
        await RunAsync(org, Get("http://internal.test/"), owner);
        await RunAsync(org, new { method = "TRACE", url = Target() }, owner);

        Assert.Equal(
            ["blocked_address", "invalid", "response"],
            collector.GetMeasurementSnapshot().Select(m => (string)m.Tags["outcome"]!).Order(StringComparer.Ordinal));
    }

    // ---- a request becomes a monitor

    [Fact]
    public async Task A_request_definition_becomes_a_monitor_with_its_secrets_encrypted()
    {
        var (owner, org) = await NewOwnerAsync();
        var created = await PostAsync(
            $"{Runner(org)}/monitor",
            new { request = new { method = "GET", url = Target("/health"), auth = new { type = "bearer", token = _secrets[4] } }, name = "Health", intervalSeconds = 300 },
            owner);

        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        var monitor = created.Json.GetProperty("monitor");
        Assert.Equal((Target("/health"), "GET", 300), (monitor.GetProperty("url").GetString(), monitor.GetProperty("method").GetString(), monitor.GetProperty("intervalSeconds").GetInt32()));
        var header = Assert.Single(monitor.GetProperty("headers").EnumerateArray());
        Assert.Equal(("Authorization", true, JsonValueKind.Null), (header.GetProperty("name").GetString(), header.GetProperty("isSecret").GetBoolean(), header.GetProperty("value").ValueKind));
        Assert.Empty(created.Json.GetProperty("notConverted").EnumerateArray());
        Assert.DoesNotContain(_secrets[4], (string)(await SqlAsync("SELECT headers::text FROM monitors WHERE organization_id = @o", ("o", org)))!, StringComparison.Ordinal);
        Assert.Empty(_target.Requests); // converting sends nothing
    }

    [Fact]
    public async Task A_run_of_the_history_becomes_a_monitor_without_the_secrets_that_were_never_stored()
    {
        var (owner, org) = await NewOwnerAsync();
        var run = (await RunAsync(org, WithSecrets(), owner)).Json.GetProperty("historyId").GetGuid();

        var created = await PostAsync($"{Runner(org)}/monitor", new { historyId = run, name = "From history", intervalSeconds = 300 }, owner);

        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        Assert.Equal(Target("/items?page=2"), created.Json.GetProperty("monitor").GetProperty("url").GetString());
        Assert.Equal(
            ["query:token", "header:X-Api-Key", "header:Authorization", "body"],
            created.Json.GetProperty("notConverted").EnumerateArray().Select(n => n.GetProperty("part").GetString()));
    }

    [Fact]
    public async Task Converting_follows_the_rules_of_monitors()
    {
        var (owner, org) = await NewOwnerAsync();
        AssertField(
            await PostAsync($"{Runner(org)}/monitor", new { request = new { method = "PUT", url = Target() }, name = "M", intervalSeconds = 300 }, owner),
            "method",
            "not_supported_by_monitors");
        AssertField(
            await PostAsync($"{Runner(org)}/monitor", new { request = Get(Target()), name = "M", intervalSeconds = 30 }, owner),
            "intervalSeconds",
            "interval_below_plan_minimum");
        AssertField(await PostAsync($"{Runner(org)}/monitor", new { name = "M", intervalSeconds = 300 }, owner), "request", "source_required");

        var viewer = await NewMemberAsync(org, owner, "Viewer");
        AssertProblem(
            await PostAsync($"{Runner(org)}/monitor", new { request = Get(Target()), name = "M", intervalSeconds = 300 }, viewer), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task Converting_respects_the_plan_limit_of_monitors()
    {
        var (owner, org) = await NewOwnerAsync();
        await UsePlanAsync(org, monitors: 1);
        var input = new { request = Get(Target()), name = "M", intervalSeconds = 300 };
        Assert.Equal(HttpStatusCode.Created, (await PostAsync($"{Runner(org)}/monitor", input, owner)).Status);

        var refused = await PostAsync($"{Runner(org)}/monitor", input, owner);

        AssertProblem(refused, HttpStatusCode.Forbidden, "plan_limit_reached");
        Assert.Equal((1, 1), (refused.Json.GetProperty("limit").GetInt32(), refused.Json.GetProperty("usage").GetInt32()));
    }
}
