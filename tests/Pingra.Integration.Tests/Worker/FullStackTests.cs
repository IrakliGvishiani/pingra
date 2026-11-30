using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pingra.Application.Checks;
using Pingra.Application.Security;
using Pingra.Infrastructure.Checks;
using Pingra.Integration.Tests.Checks;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Monitors;

namespace Pingra.Integration.Tests.Worker;

/// <summary>
/// The real API, the real Worker loop and the real executor on one database. Only DNS and the socket are replaced, so
/// that nothing but servers of this process can be reached.
/// </summary>
[Collection(AccountsCollection.Name)]
public sealed class FullStackTests(AccountsFixture fixture) : MonitorsTest(fixture)
{
    private readonly FakeDnsResolver _dns = new FakeDnsResolver().Answer("localhost", "127.0.0.1").Answer("internal.test", "127.0.0.1");

    private async Task<WorkerNode> StartWorkerAsync()
    {
        // Monitors that other tests of the collection left behind.
        await SqlAsync("UPDATE monitors SET is_paused = true");
        var node = new WorkerNode(
            Fixture.Factory.DatabaseConnectionString,
            Fixture.Time,
            executor: null,
            new() { ["Checks:AllowedPrivateHosts:0"] = "localhost" },
            Fixture.Factory.Services.GetRequiredService<ISecretProtector>(),
            configure: services => services
                .AddSingleton<IDnsResolver>(_dns)
                .AddSingleton<IEndpointConnector>(new RecordingConnector()));
        await node.Runner.StartAsync(Ct);
        return node;
    }

    private static async Task WaitAsync(Func<Task<bool>> condition, string what)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), what);
            await Task.Delay(50, Ct);
        }
    }

    private async Task<int> ResultsAsync(string path, TestUser user) =>
        (await GetAsync($"{path}/results", user)).Json.GetProperty("totalCount").GetInt32();

    /// <summary>Asks for a check through the API and waits for its result.</summary>
    private async Task CheckNowAsync(string path, TestUser user)
    {
        var before = await ResultsAsync(path, user);
        Advance(11);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, (await PostAsync($"{path}/check-now", user: user)).Status);
        await WaitAsync(async () => await ResultsAsync(path, user) > before, "The requested check did not arrive.");
    }

    [Fact]
    public async Task A_monitor_fails_and_recovers_and_the_api_shows_it()
    {
        var failing = false;
        await using var target = await TestServer.StartAsync(context =>
        {
            context.Response.StatusCode = failing ? 503 : 200;
            return context.Response.WriteAsync("ok");
        });
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await using var node = await StartWorkerAsync();
        var path = $"{Root(org)}/{Id(await CreateAsync(org, owner, new(Valid("Stack", $"http://localhost:{target.Port}/ok?token=in-the-url"))
        {
            ["headers"] = new[] { new { name = "X-Token", value = "change_me-full-stack", isSecret = true } },
            ["bodyContains"] = "ok",
            ["failureThreshold"] = 2,
            ["recoveryThreshold"] = 2,
        }))}";
        async Task<string> State() => (await GetAsync(path, owner)).Text("state");

        // A new monitor is due at once.
        await WaitAsync(async () => await ResultsAsync(path, owner) == 1, "The first check did not arrive.");
        Assert.Equal("Up", await State());
        Assert.Equal("change_me-full-stack", target.Requests.First().Headers["X-Token"]);

        failing = true;
        await CheckNowAsync(path, owner);
        Assert.Equal("Up", await State());
        await CheckNowAsync(path, owner);
        Assert.Equal("Down", await State());

        failing = false;
        await CheckNowAsync(path, owner);
        Assert.Equal("Down", await State());
        await CheckNowAsync(path, owner);
        Assert.Equal("Up", await State());

        var monitor = await GetAsync(path, owner);
        Assert.Equal((200, System.Text.Json.JsonValueKind.Null), (monitor.Json.GetProperty("lastStatusCode").GetInt32(), monitor.Json.GetProperty("lastErrorType").ValueKind));
        var results = await GetAsync($"{path}/results", owner);
        Assert.Equal(
            ["200", "200", "503 UnexpectedStatus", "503 UnexpectedStatus", "200"],
            results.Json.GetProperty("items").EnumerateArray().Select(r =>
                $"{r.GetProperty("statusCode").GetInt32()} {r.GetProperty("errorType").GetString()}".Trim()));
        var stats = (await GetAsync($"{path}/stats?range=1h", owner)).Json;
        Assert.Equal((5, 2, 60.0), (stats.GetProperty("total").GetInt32(), stats.GetProperty("failures").GetInt32(), stats.GetProperty("uptimePercent").GetDouble()));
        Assert.Equal(1, (await GetAsync(Root(org), owner)).Json.GetProperty("summary").GetProperty("up").GetInt32());

        await node.Runner.StopAsync(Ct);
        var row = (string)(await SqlAsync("SELECT string_agg(r::text, ' ') FROM check_results r WHERE organization_id = @o", ("o", org)))!;
        var logs = string.Join('\n', node.Logs.GetSnapshot().Select(l => l.Message + l.Exception));
        Assert.All(new[] { "change_me-full-stack", "in-the-url" }, s =>
        {
            Assert.DoesNotContain(s, results.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(s, row, StringComparison.Ordinal);
            Assert.DoesNotContain(s, logs, StringComparison.Ordinal);
        });
        Assert.DoesNotContain(node.Logs.GetSnapshot(), l => l.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task An_internal_target_is_blocked_and_a_paused_monitor_rests()
    {
        await using var target = await TestServer.StartAsync(_ => Task.CompletedTask);
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await using var node = await StartWorkerAsync();
        var path = $"{Root(org)}/{Id(await CreateAsync(org, owner, Valid("Internal", $"http://internal.test:{target.Port}/")))}";

        await WaitAsync(async () => await ResultsAsync(path, owner) == 1, "The check did not arrive.");
        var result = (await GetAsync($"{path}/results", owner)).Json.GetProperty("items")[0];
        Assert.Equal("Blocked", result.GetProperty("errorType").GetString());
        Assert.DoesNotContain("127.0.0.1", result.GetRawText(), StringComparison.Ordinal);
        Assert.Empty(target.Requests);

        await PostAsync($"{path}/pause", user: owner);
        Advance(600);
        await Task.Delay(400, Ct);
        Assert.Equal(1, await ResultsAsync(path, owner));
        await PostAsync($"{path}/resume", user: owner);
        await WaitAsync(async () => await ResultsAsync(path, owner) == 2, "Resuming did not make it due.");
        await node.Runner.StopAsync(Ct);
    }
}
