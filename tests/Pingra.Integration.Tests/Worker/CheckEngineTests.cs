using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pingra.Application.Checks;
using Pingra.Application.Common;
using Pingra.Application.Security;
using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Worker.Checks;

namespace Pingra.Integration.Tests.Worker;

[Collection(PostgresCollection.Name)]
public sealed class LeaseTests(PostgresFixture postgres) : CheckEngineTest(postgres)
{
    private static IEnumerable<Guid> Ids(IEnumerable<ClaimedMonitor> claimed) => claimed.Select(m => m.Id);

    [Fact]
    public async Task Claims_due_monitors_of_all_organizations_the_oldest_first()
    {
        var other = await NewOrganizationAsync();
        var second = await NewMonitorAsync(20);
        var first = await NewMonitorAsync(30, organization: other);
        var third = await NewMonitorAsync(10);
        await NewMonitorAsync(-5); // not due yet
        var paused = await NewMonitorAsync(60);
        await EditAsync(paused, m => m.Pause(Now));

        var claimed = await ClaimAsync(NewNode());

        Assert.Equal([first, second, third], Ids(claimed));
        Assert.Equal([other, OrganizationId, OrganizationId], claimed.Select(m => m.OrganizationId));
    }

    [Fact]
    public async Task A_small_batch_takes_the_oldest()
    {
        await NewMonitorAsync(10);
        var oldest = await NewMonitorAsync(30);
        var older = await NewMonitorAsync(20);
        Assert.Equal([oldest, older], Ids(await ClaimAsync(NewNode(), 2)));
    }

    [Fact]
    public async Task Due_means_now_or_earlier()
    {
        var id = await NewMonitorAsync();
        await SqlAsync("UPDATE monitors SET next_run_at = @t", ("t", Now.AddHours(1)));
        Assert.Empty(await ClaimAsync(NewNode()));
        Time.Offset += TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1);
        Assert.Equal([id], Ids(await ClaimAsync(NewNode())));
    }

    [Fact]
    public async Task A_lease_lasts_for_the_timeout_and_a_margin()
    {
        var id = await NewMonitorAsync(timeout: 17);
        var before = Now;
        var node = NewNode();
        await ClaimAsync(node);
        var monitor = await ReadAsync(id);
        Assert.Equal(node.Id, monitor.LeaseOwner);
        Assert.InRange((monitor.LeaseUntil!.Value - before).TotalSeconds, 47, 50);
    }

    [Fact]
    public async Task What_a_crashed_worker_held_is_free_when_its_lease_ends()
    {
        var id = await NewMonitorAsync(timeout: 10);
        Assert.Single(await ClaimAsync(NewNode()));

        Time.Offset += TimeSpan.FromSeconds(35);
        Assert.Empty(await ClaimAsync(NewNode()));
        Time.Offset += TimeSpan.FromSeconds(6);
        var successor = NewNode();
        Assert.Equal([id], Ids(await ClaimAsync(successor)));
        Assert.Equal(successor.Id, (await ReadAsync(id)).LeaseOwner);
    }

    /// <summary>
    /// Eight claimers that start at the same moment, several rounds. Random by nature: the proof is the next test, this
    /// one looks for what nobody thought of.
    /// </summary>
    [Fact]
    public async Task Parallel_workers_claim_every_monitor_exactly_once()
    {
        const int Claimers = 8;
        const int Monitors = 120;
        const int Rounds = 5;
        for (var i = 0; i < Monitors; i++)
        {
            await NewMonitorAsync(i + 1);
        }

        var node = NewNode();
        for (var round = 0; round < Rounds; round++)
        {
            var all = new ConcurrentBag<Guid>();
            using var start = new Barrier(Claimers);
            await Task.WhenAll(Enumerable.Range(0, Claimers).Select(n => Task.Factory.StartNew(
                async () =>
                {
                    await using var scope = node.Services.CreateAsyncScope();
                    var leases = scope.ServiceProvider.GetRequiredService<IMonitorLeases>();
                    await leases.ClaimAsync("warm-up", 0, Now, Ct); // opens the connection
                    start.SignalAndWait(Ct);
                    while (await leases.ClaimAsync($"w{n}", 4, Now, Ct) is { Count: > 0 } claimed)
                    {
                        claimed.ToList().ForEach(m => all.Add(m.Id));
                    }
                },
                Ct,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap()));

            Assert.Equal((Monitors, Monitors), (all.Count, all.Distinct().Count()));
            await SqlAsync("UPDATE monitors SET lease_owner = NULL, lease_until = NULL");
        }
    }

    [Fact]
    public async Task Rows_that_another_worker_is_claiming_are_skipped_without_waiting()
    {
        // Two claims that really overlap: the first one is not committed yet.
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add(await NewMonitorAsync(10 - i));
        }

        var a = NewNode();
        var b = NewNode();
        await using var scope = a.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var first = await scope.ServiceProvider.GetRequiredService<IMonitorLeases>().ClaimAsync(a.Id, 2, Now, Ct);

        var second = await ClaimAsync(b).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal(ids[..2], Ids(first));
        Assert.Equal(ids[2..], Ids(second));
    }

    [Fact]
    public async Task Releasing_gives_back_only_the_own_leases()
    {
        var a = NewNode();
        var b = NewNode();
        var mine = await NewMonitorAsync(20);
        var other = await NewMonitorAsync(10);
        await ClaimAsync(a, 1);
        await ClaimAsync(b, 1);

        await using var scope = a.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IMonitorLeases>().ReleaseAllAsync(a.Id, Ct));

        Assert.Null((await ReadAsync(mine)).LeaseOwner);
        Assert.Equal(b.Id, (await ReadAsync(other)).LeaseOwner);
    }

    [Fact]
    public async Task The_index_of_results_is_there()
    {
        var index = (string)(await SqlAsync("SELECT indexdef FROM pg_indexes WHERE tablename = 'check_results' AND indexname LIKE 'ix_%'"))!;
        Assert.Contains("(monitor_id, checked_at DESC)", index, StringComparison.Ordinal);
        Assert.Equal("bigint", await SqlAsync("SELECT data_type FROM information_schema.columns WHERE table_name = 'check_results' AND column_name = 'id'"));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class CompleteCheckTests(PostgresFixture postgres) : CheckEngineTest(postgres)
{
    private Task<string> RowAsync(Guid id) => Task.Run(async () =>
        (string)(await SqlAsync("SELECT m::text FROM monitors m WHERE id = @id", ("id", id)))!);

    [Fact]
    public async Task Writes_the_result_and_the_monitor_together()
    {
        var other = await NewOrganizationAsync();
        var id = await NewMonitorAsync(failures: 1, organization: other);
        var node = NewNode();
        await ClaimAsync(node);

        var completion = await CompleteAsync(node, id, Failure, organization: other);

        Assert.Equal(new CheckCompletion(CompletionStatus.Recorded, StateTransition.WentDown), completion);
        var result = await InTenantAsync(other, db => db.CheckResults.SingleAsync(Ct));
        Assert.Equal((id, other, false, node.Id), (result.MonitorId, result.OrganizationId, result.Success, result.WorkerId));
        Assert.Equal((null, null, CheckErrorType.Timeout, "No answer."), (result.StatusCode, result.ResponseMs, result.ErrorType, result.ErrorMessage));
        var monitor = await ReadAsync(id, other);
        Assert.Equal((MonitorState.Down, 1, CheckErrorType.Timeout), (monitor.State, monitor.ConsecutiveFailures, monitor.LastErrorType));
        Assert.Equal((null, null), (monitor.LeaseOwner, monitor.LeaseUntil));
        Assert.Equal(result.CheckedAt, monitor.LastCheckedAt);
        Assert.Equal(300, (monitor.NextRunAt - result.CheckedAt).TotalSeconds, 3);
    }

    [Fact]
    public async Task A_success_keeps_its_measurement()
    {
        var id = await NewMonitorAsync();
        var node = NewNode();
        await ClaimAsync(node);
        await CompleteAsync(node, id, Success);
        var result = await InTenantAsync(OrganizationId, db => db.CheckResults.SingleAsync(Ct));
        Assert.Equal((true, 200, 12, (CheckErrorType?)null), (result.Success, result.StatusCode, result.ResponseMs, result.ErrorType));
        var monitor = await ReadAsync(id);
        Assert.Equal((MonitorState.Up, 200, 12), (monitor.State, monitor.LastStatusCode, monitor.LastResponseMs));
    }

    [Fact]
    public async Task A_stale_worker_cannot_overwrite_its_successor()
    {
        var id = await NewMonitorAsync(failures: 1);
        var stale = NewNode();
        await ClaimAsync(stale);
        Time.Offset += TimeSpan.FromSeconds(60);
        var successor = NewNode();
        await ClaimAsync(successor);

        // While the successor works, and after it is done.
        var before = await RowAsync(id);
        Assert.Equal(CompletionStatus.LeaseLost, (await CompleteAsync(stale, id, Failure)).Status);
        Assert.Equal(before, await RowAsync(id));
        Assert.Equal(CompletionStatus.Recorded, (await CompleteAsync(successor, id, Success)).Status);
        var done = await RowAsync(id);
        Assert.Equal(CompletionStatus.LeaseLost, (await CompleteAsync(stale, id, Failure)).Status);

        Assert.Equal(done, await RowAsync(id));
        Assert.Equal(1, await CountAsync("check_results"));
        Assert.Equal(1, await CountAsync($"check_results WHERE worker_id = '{successor.Id}'"));
    }

    [Fact]
    public async Task An_expired_lease_counts_for_nothing_although_nobody_took_it()
    {
        var id = await NewMonitorAsync();
        var node = NewNode();
        await ClaimAsync(node);
        Time.Offset += TimeSpan.FromSeconds(60);
        Assert.Equal(CompletionStatus.LeaseLost, (await CompleteAsync(node, id, Success)).Status);
        Assert.Equal(0, await CountAsync("check_results"));
    }

    [Fact]
    public async Task Only_one_of_two_parallel_completions_counts()
    {
        var id = await NewMonitorAsync();
        var node = NewNode();
        await ClaimAsync(node);
        var completions = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => CompleteAsync(node, id, Success)));
        Assert.Single(completions, c => c.Status == CompletionStatus.Recorded);
        Assert.Equal(1, await CountAsync("check_results"));
    }

    [Fact]
    public async Task Changed_settings_discard_the_result_and_make_the_monitor_due()
    {
        var id = await NewMonitorAsync(failures: 1);
        var node = NewNode();
        await ClaimAsync(node);
        var version = (await ReadAsync(id)).SettingsVersion;
        await EditAsync(id, m => m.ReplaceHeaders([MonitorHeader.Plain("X", "1")], Now));

        Assert.Equal(CompletionStatus.SettingsChanged, (await CompleteAsync(node, id, Failure, version)).Status);

        Assert.Equal(0, await CountAsync("check_results"));
        var monitor = await ReadAsync(id);
        Assert.Equal((MonitorState.Unknown, 0), (monitor.State, monitor.ConsecutiveFailures));
        Assert.Single(await ClaimAsync(NewNode()));
    }

    [Fact]
    public async Task A_deleted_monitor_is_discarded_silently()
    {
        var id = await NewMonitorAsync();
        var node = NewNode();
        await ClaimAsync(node);
        await InTenantAsync(OrganizationId, db => db.Monitors.Where(m => m.Id == id).ExecuteDeleteAsync(Ct));
        Assert.Equal(CompletionStatus.MonitorGone, (await CompleteAsync(node, id, Success, 1)).Status);
        Assert.Equal(0, await CountAsync("check_results"));
    }

    [Fact]
    public async Task A_result_of_a_paused_monitor_is_recorded_and_changes_nothing()
    {
        var id = await NewMonitorAsync(failures: 1);
        var node = NewNode();
        await ClaimAsync(node);
        await EditAsync(id, m => m.Pause(Now));
        var due = (await ReadAsync(id)).NextRunAt;

        Assert.Equal(new CheckCompletion(CompletionStatus.Recorded), await CompleteAsync(node, id, Failure));

        Assert.Equal(1, await CountAsync("check_results"));
        var monitor = await ReadAsync(id);
        Assert.Equal((MonitorState.Unknown, 0, (DateTimeOffset?)null), (monitor.State, monitor.ConsecutiveFailures, monitor.LastCheckedAt));
        Assert.Equal((due, (string?)null), (monitor.NextRunAt, monitor.LeaseOwner));
        Assert.Empty(await ClaimAsync(node));
    }

    [Fact]
    public async Task When_the_result_cannot_be_written_the_monitor_does_not_change_either()
    {
        var id = await NewMonitorAsync(failures: 1);
        var node = NewNode();
        await ClaimAsync(node);
        await SqlAsync("ALTER TABLE check_results ADD CONSTRAINT refuse CHECK (success)");
        var before = await RowAsync(id);
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => CompleteAsync(node, id, Failure));
        Assert.Equal(before, await RowAsync(id));
    }

    [Fact]
    public async Task A_completion_waits_for_an_edit_that_is_not_committed_yet()
    {
        var id = await NewMonitorAsync();
        var node = NewNode();
        await ClaimAsync(node);
        var version = (await ReadAsync(id)).SettingsVersion;

        Task<CheckCompletion> completing = null!;
        await InTenantAsync(OrganizationId, async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            db.Monitors.Single(m => m.Id == id).ReplaceHeaders([MonitorHeader.Plain("X", "1")], Now);
            await db.SaveChangesAsync(Ct);
            completing = CompleteAsync(node, id, Success, version);
            await Task.Delay(300, Ct);
            Assert.False(completing.IsCompleted);
            await transaction.CommitAsync(Ct);
            return true;
        });

        Assert.Equal(CompletionStatus.SettingsChanged, (await completing).Status);
        Assert.Equal(0, await CountAsync("check_results"));
        Assert.Equal("X", Assert.Single((await ReadAsync(id)).Headers).Name);
    }

    [Fact]
    public async Task Another_organization_cannot_complete_or_see_it()
    {
        var other = await NewOrganizationAsync();
        var id = await NewMonitorAsync();
        var node = NewNode();
        await ClaimAsync(node);
        Assert.Equal(CompletionStatus.MonitorGone, (await CompleteAsync(node, id, Success, organization: other)).Status);

        await CompleteAsync(node, id, Success);
        Assert.Equal(0, await InTenantAsync(other, db => db.CheckResults.CountAsync(Ct)));
        Assert.Equal(0, await InTenantAsync(other, db => db.CheckResults.ExecuteDeleteAsync(Ct)));
        Assert.Equal(1, await InTenantAsync(OrganizationId, db => db.CheckResults.CountAsync(Ct)));
    }

    [Theory]
    [InlineData("monitors")]
    [InlineData("organizations")]
    public async Task Results_go_with_their_monitor_and_organization(string table)
    {
        var id = await NewMonitorAsync();
        var node = NewNode();
        await ClaimAsync(node);
        await CompleteAsync(node, id, Success);
        await SqlAsync($"DELETE FROM {table} WHERE id = @id", ("id", table == "monitors" ? id : OrganizationId));
        Assert.Equal(0, await CountAsync("check_results"));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class CheckRunnerTests(PostgresFixture postgres) : CheckEngineTest(postgres)
{
    private static TaskCompletionSource<CheckExchange> NewAnswer() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task Two_workers_check_every_due_monitor_exactly_once()
    {
        Executor.Answer = async (_, ct) =>
        {
            await Task.Delay(20, ct);
            return ScriptedExecutor.Ok;
        };
        for (var i = 0; i < 40; i++)
        {
            await NewMonitorAsync(i + 1);
        }

        var a = NewNode(new() { ["Checks:MaxConcurrency"] = "5" });
        var b = NewNode(new() { ["Checks:MaxConcurrency"] = "5" });
        await Task.WhenAll(a.Runner.StartAsync(Ct), b.Runner.StartAsync(Ct));
        await WaitForResultsAsync(40);
        await Task.Delay(300, Ct); // a second round would be wrong
        await Task.WhenAll(a.Runner.StopAsync(Ct), b.Runner.StopAsync(Ct));

        Assert.Equal(40, await CountAsync("check_results"));
        Assert.Equal(40L, await SqlAsync("SELECT count(DISTINCT monitor_id) FROM check_results"));
        Assert.Equal(40, Executor.Requests.Count);
        Assert.Equal(2L, await SqlAsync("SELECT count(DISTINCT worker_id) FROM check_results"));
        Assert.Equal(0, await CountAsync("monitors WHERE lease_owner IS NOT NULL OR state <> 'Up'"));
    }

    [Fact]
    public async Task Claims_no_more_than_the_free_slots()
    {
        var gate = NewAnswer();
        Executor.Answer = (_, ct) => gate.Task.WaitAsync(ct);
        for (var i = 0; i < 8; i++)
        {
            await NewMonitorAsync(i + 1);
        }

        var node = NewNode(new() { ["Checks:MaxConcurrency"] = "3" });
        await node.Runner.StartAsync(Ct);
        await WaitAsync(() => Task.FromResult(Executor.Requests.Count == 3), "3 checks did not start");
        await Task.Delay(300, Ct);
        Assert.Equal(3, await CountAsync("monitors WHERE lease_owner IS NOT NULL"));

        gate.SetResult(ScriptedExecutor.Ok);
        await WaitForResultsAsync(8);
        await node.Runner.StopAsync(Ct);
        Assert.Equal(3, Executor.MaxParallel);
    }

    [Fact]
    public async Task The_oldest_run_first_and_missed_runs_are_not_caught_up()
    {
        foreach (var (hours, path) in new[] { (1, "c"), (8, "a"), (3, "b") })
        {
            await NewMonitorAsync(hours * 3600, path);
        }

        var node = NewNode(new() { ["Checks:MaxConcurrency"] = "1" });
        await node.Runner.StartAsync(Ct);
        await WaitForResultsAsync(3);
        await Task.Delay(300, Ct);
        await node.Runner.StopAsync(Ct);

        Assert.Equal(["/a", "/b", "/c"], Executor.Requests.Select(r => new Uri(r.Url.Value).AbsolutePath));
        Assert.Equal(3, await CountAsync("check_results"));
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM monitors WHERE next_run_at <= @now", ("now", Now.AddMinutes(4))));
    }

    [Fact]
    public async Task A_worker_that_died_is_replaced_when_its_lease_ends()
    {
        var id = await NewMonitorAsync();
        await ClaimAsync(NewNode()); // and nothing more ever happens there

        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await Task.Delay(300, Ct);
        Assert.Empty(Executor.Requests);

        Time.Offset += TimeSpan.FromSeconds(45);
        await WaitForResultsAsync(1);
        await node.Runner.StopAsync(Ct);
        Assert.Equal(1, await CountAsync($"check_results WHERE monitor_id = '{id}' AND worker_id = '{node.Id}'"));
    }

    [Fact]
    public async Task An_edit_during_a_check_leads_to_a_new_check_with_the_new_settings()
    {
        var id = await NewMonitorAsync(path: "old");
        var gate = NewAnswer();
        Executor.Answer = (request, ct) =>
            request.Url.Value.EndsWith("/old", StringComparison.Ordinal) ? gate.Task.WaitAsync(ct) : Task.FromResult(ScriptedExecutor.Ok);
        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await WaitAsync(() => Task.FromResult(Executor.Requests.Count == 1), "the check did not start");

        await EditAsync(id, m => m.ChangeTarget(
            MonitorTarget.Create(MonitorUrl.FromStorage("https://example.com/new"), MonitorMethod.GET, null, [])!, Now));
        gate.SetResult(CheckExchange.Failed(CheckErrorType.Timeout, "x"));
        await WaitForResultsAsync(1);
        await node.Runner.StopAsync(Ct);

        Assert.Equal(["/old", "/new"], Executor.Requests.Select(r => new Uri(r.Url.Value).AbsolutePath));
        Assert.Equal(1, await CountAsync("check_results WHERE success"));
        Assert.Equal(MonitorState.Up, (await ReadAsync(id)).State);
    }

    [Fact]
    public async Task A_delete_during_a_check_is_harmless()
    {
        var id = await NewMonitorAsync();
        var gate = NewAnswer();
        Executor.Answer = (_, ct) => gate.Task.WaitAsync(ct);
        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await WaitAsync(() => Task.FromResult(Executor.Requests.Count == 1), "the check did not start");
        await InTenantAsync(OrganizationId, db => db.Monitors.Where(m => m.Id == id).ExecuteDeleteAsync(Ct));
        gate.SetResult(ScriptedExecutor.Ok);
        await WaitAsync(
            () => Task.FromResult(node.Logs.GetSnapshot().Any(l => l.Message.Contains("MonitorGone", StringComparison.Ordinal))), "not discarded");

        await NewMonitorAsync(); // the loop goes on
        await WaitForResultsAsync(1);
        await node.Runner.StopAsync(Ct);
        Assert.DoesNotContain(node.Logs.GetSnapshot(), l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task An_unreadable_secret_is_a_result_and_the_loop_goes_on()
    {
        var broken = await NewMonitorAsync(10, failures: 1, headers: MonitorHeader.Secret("X-Token", new ProtectedValue("v1:gone:AAAA")));
        var fine = await NewMonitorAsync(5);
        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await WaitForResultsAsync(2);
        await node.Runner.StopAsync(Ct);

        Assert.Equal("ConfigurationError", await SqlAsync("SELECT error_type FROM check_results WHERE monitor_id = @id", ("id", broken)));
        var message = (string)(await SqlAsync("SELECT error_message FROM check_results WHERE monitor_id = @id", ("id", broken)))!;
        Assert.DoesNotContain("X-Token", message, StringComparison.Ordinal);
        Assert.DoesNotContain("v1:", message, StringComparison.Ordinal);
        var monitor = await ReadAsync(broken);
        Assert.Equal((MonitorState.Unknown, 0, CheckErrorType.ConfigurationError), (monitor.State, monitor.ConsecutiveFailures, monitor.LastErrorType));
        Assert.True(monitor.NextRunAt > Now.AddMinutes(4));
        Assert.Equal(MonitorState.Up, (await ReadAsync(fine)).State);
        Assert.Single(Executor.Requests);
    }

    [Fact]
    public async Task A_check_that_breaks_is_recorded_without_details_and_does_not_stop_the_others()
    {
        var broken = await NewMonitorAsync(10, "broken", failures: 1);
        await NewMonitorAsync(5, "fine", headers: MonitorHeader.Plain("X-Plain", "plain-leak"));
        Executor.Answer = (request, _) => request.Url.Value.EndsWith("/broken", StringComparison.Ordinal)
            ? throw new InvalidOperationException("secret-leak https://example.com/?token=leak")
            : Task.FromResult(ScriptedExecutor.Ok);
        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await WaitForResultsAsync(2);
        await NewMonitorAsync(1, "later");
        await WaitForResultsAsync(3);
        await node.Runner.StopAsync(Ct);

        Assert.Equal("InternalError", await SqlAsync("SELECT error_type FROM check_results WHERE monitor_id = @id AND NOT success", ("id", broken)));
        var row = (string)(await SqlAsync("SELECT r::text FROM check_results r WHERE monitor_id = @id", ("id", broken)))!;
        Assert.DoesNotContain("leak", row, StringComparison.Ordinal);
        var monitor = await ReadAsync(broken);
        Assert.Equal((MonitorState.Unknown, 0, CheckErrorType.InternalError), (monitor.State, monitor.ConsecutiveFailures, monitor.LastErrorType));
        Assert.Null(monitor.LeaseOwner);
        Assert.True(monitor.NextRunAt > Now.AddMinutes(4)); // scheduled like after any other check

        var logs = node.Logs.GetSnapshot();
        var error = Assert.Single(logs, l => l.Level == LogLevel.Error);
        Assert.Equal($"Internal error in the check of monitor {broken} on worker {node.Id} (InvalidOperationException)", error.Message);
        Assert.All(logs, l => Assert.DoesNotContain("leak", l.Message + l.Exception, StringComparison.Ordinal));
        Assert.All(logs, l => Assert.DoesNotContain("example.com", l.Message + l.Exception, StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_the_result_cannot_be_written_the_lease_stays_and_the_loop_goes_on()
    {
        var id = await NewMonitorAsync(10);
        await SqlAsync("ALTER TABLE check_results ADD CONSTRAINT refuse CHECK (false) NOT VALID");
        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await WaitAsync(() => Task.FromResult(node.Logs.GetSnapshot().Any(l => l.Level == LogLevel.Error)), "no error");
        await SqlAsync("ALTER TABLE check_results DROP CONSTRAINT refuse");
        await NewMonitorAsync(1);
        await WaitForResultsAsync(1);

        Assert.Equal(node.Id, (await ReadAsync(id)).LeaseOwner); // not tried again in a tight loop
        await node.Runner.StopAsync(Ct);
        // EF logs errors of its own. Neither contains values.
        var error = Assert.Single(node.Logs.GetSnapshot(), l => l.Level == LogLevel.Error && l.Category!.StartsWith("Pingra", StringComparison.Ordinal));
        Assert.Equal($"The check of monitor {id} on worker {node.Id} broke (DbUpdateException)", error.Message);
        Assert.All(node.Logs.GetSnapshot(), l => Assert.DoesNotContain("example.com", l.Message + l.Exception, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreachable_table_does_not_end_the_loop()
    {
        await SqlAsync("ALTER TABLE monitors RENAME TO monitors_away");
        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await WaitAsync(
            () => Task.FromResult(node.Logs.GetSnapshot().Any(l => l.Message.Contains("could not claim", StringComparison.Ordinal))), "no error");
        await SqlAsync("ALTER TABLE monitors_away RENAME TO monitors");
        await NewMonitorAsync();
        await WaitForResultsAsync(1);
        await node.Runner.StopAsync(Ct);
        Assert.True(node.Runner.ExecuteTask!.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Shutdown_lets_running_checks_finish_and_claims_nothing_more()
    {
        var gate = NewAnswer();
        Executor.Answer = (_, ct) => gate.Task.WaitAsync(ct);
        await NewMonitorAsync(10);
        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await WaitAsync(() => Task.FromResult(Executor.Requests.Count == 1), "the check did not start");

        var stopping = node.Runner.StopAsync(Ct);
        await NewMonitorAsync(5);
        await Task.Delay(200, Ct);
        Assert.False(stopping.IsCompleted);
        gate.SetResult(ScriptedExecutor.Ok);
        await stopping;

        Assert.Single(Executor.Requests);
        Assert.Equal(1, await CountAsync("check_results"));
        Assert.Equal(0, await CountAsync("monitors WHERE lease_owner IS NOT NULL"));
    }

    [Fact]
    public async Task Shutdown_aborts_what_does_not_finish_and_releases_its_lease()
    {
        Executor.Answer = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return ScriptedExecutor.Ok;
        };
        var id = await NewMonitorAsync();
        var node = NewNode(new() { ["Checks:ShutdownGracePeriod"] = "00:00:00.200" });
        await node.Runner.StartAsync(Ct);
        await WaitAsync(() => Task.FromResult(Executor.Requests.Count == 1), "the check did not start");

        await node.Runner.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(0, await CountAsync("check_results"));
        Assert.Equal([id], (await ClaimAsync(NewNode())).Select(m => m.Id)); // at once, without waiting for the lease
        Assert.DoesNotContain(node.Logs.GetSnapshot(), l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task A_result_that_arrives_after_the_lease_is_not_written()
    {
        var gate = NewAnswer();
        Executor.Answer = (_, ct) => gate.Task.WaitAsync(ct);
        await NewMonitorAsync();
        var node = NewNode();
        await node.Runner.StartAsync(Ct);
        await WaitAsync(() => Task.FromResult(Executor.Requests.Count == 1), "the check did not start");
        await SqlAsync("UPDATE monitors SET lease_owner = 'somebody-else'");
        gate.SetResult(ScriptedExecutor.Ok);
        await WaitAsync(
            () => Task.FromResult(node.Logs.GetSnapshot().Any(l => l.Message.Contains("LeaseLost", StringComparison.Ordinal))), "not discarded");
        await node.Runner.StopAsync(Ct);
        Assert.Equal(0, await CountAsync("check_results"));
        Assert.Equal(1, await CountAsync("monitors WHERE lease_owner = 'somebody-else'"));
    }

    [Theory]
    [InlineData("Checks:MaxConcurrency", "0")]
    [InlineData("Checks:PollInterval", "00:00:00")]
    [InlineData("Checks:ShutdownGracePeriod", "00:00:30")]
    public void Impossible_options_are_refused(string key, string value) => Assert.Throws<OptionsValidationException>(
        () => NewNode(new() { [key] = value }).Services.GetRequiredService<IOptions<CheckRunnerOptions>>().Value);
}
