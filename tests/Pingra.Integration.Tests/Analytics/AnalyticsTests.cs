using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pingra.Domain.Analytics;
using Pingra.Domain.Organizations;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Worker;
using Pingra.Worker.Analytics;

namespace Pingra.Integration.Tests.Analytics;

/// <summary>
/// Raw results written directly, then the real jobs of the Worker on real PostgreSQL. The clock stands still at <see cref="Start"/>
/// and moves only when a test moves it: rollups are cut at hours and days, so with the real clock a test would depend on the
/// minute it runs in (CI failure of 2026-12-05).
/// </summary>
public abstract class AnalyticsTest : CheckEngineTest
{
    /// <summary>The middle of an hour and of a day.</summary>
    protected static readonly DateTimeOffset Start = new(2026, 12, 5, 14, 30, 0, TimeSpan.Zero);

    protected AnalyticsTest(PostgresFixture postgres)
        : base(postgres) => FakeClock = UseFakeClock(Start);

    protected FakeTimeProvider FakeClock { get; }

    protected static readonly Dictionary<string, string?> Fast = new()
    {
        ["Rollups:Settle"] = "00:02:00",
        ["Rollups:Trailing"] = "01:00:00",
        ["Rollups:HoursPerBatch"] = "6",
        ["Rollups:MaxBatchesPerRun"] = "1000",
        ["Retention:PauseBetweenBatches"] = "00:00:00",
    };

    protected static Dictionary<string, string?> With(params (string Key, string Value)[] settings)
    {
        var all = new Dictionary<string, string?>(Fast);
        foreach (var (key, value) in settings)
        {
            all[key] = value;
        }

        return all;
    }

    /// <summary>A full hour some hours ago.</summary>
    protected DateTimeOffset HoursAgo(int hours) => RollupSchedule.HourOf(Now).AddHours(-hours);

    protected async Task AddResultAsync(Guid monitor, DateTimeOffset at, bool success = true, int? ms = 100, string? error = null, Guid? organization = null) =>
        await SqlAsync(
            """
            INSERT INTO check_results (monitor_id, organization_id, checked_at, success, response_ms, error_type, worker_id)
            VALUES (@m, @o, @t, @s, @ms, @e, 'w')
            """,
            ("m", monitor),
            ("o", organization ?? OrganizationId),
            ("t", at),
            ("s", success),
            ("ms", (object?)ms ?? DBNull.Value),
            ("e", (object?)error ?? DBNull.Value));

    protected async Task<int> RollUpAsync(Dictionary<string, string?>? settings = null) =>
        await NewNode(settings ?? Fast).Services.GetRequiredService<RollupRun>().ExecuteAsync(Ct);

    protected async Task<IReadOnlyDictionary<string, int>> PurgeAsync(Dictionary<string, string?>? settings = null) =>
        await NewNode(settings ?? Fast).Services.GetRequiredService<RetentionRun>().ExecuteAsync(Ct);

    protected Task<List<CheckRollup>> RollupsAsync(RollupGranularity granularity, Guid? organization = null) => InTenantAsync(
        organization ?? OrganizationId,
        db => db.CheckRollups.AsNoTracking().Where(r => r.Granularity == granularity).OrderBy(r => r.MonitorId).ThenBy(r => r.BucketStart).ToListAsync(Ct));

    protected async Task<DateTimeOffset?> WatermarkAsync() =>
        await SqlAsync("SELECT watermark FROM worker_jobs WHERE name = 'rollups'") is DateTime time ? new DateTimeOffset(time, TimeSpan.Zero) : null;

    protected static string Describe(IEnumerable<CheckRollup> rollups) => string.Join(" | ", rollups.Select(r =>
        $"{r.MonitorId:N}/{r.BucketStart:O} {r.Total}/{r.Counted}/{r.Successes}/{r.Failures} {r.LatencyCount}/{r.LatencySumMs}/{r.LatencyMinMs}/{r.LatencyMaxMs} "
        + string.Join(',', r.Errors.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}={e.Value}")) + " " + string.Join(',', r.Histogram)));
}

[Collection(PostgresCollection.Name)]
public sealed class RollupTests(PostgresFixture postgres) : AnalyticsTest(postgres)
{
    [Fact]
    public async Task A_backfill_rolls_up_every_hour_and_day_and_sets_the_watermark()
    {
        var (a, b) = (await NewMonitorAsync(), await NewMonitorAsync());
        for (var hour = 1; hour <= 50; hour++)
        {
            await AddResultAsync(a, HoursAgo(hour).AddMinutes(5), ms: hour);
            await AddResultAsync(a, HoursAgo(hour).AddMinutes(35), success: hour % 10 != 0, ms: 2 * hour, error: hour % 10 != 0 ? null : "Timeout");
        }

        await AddResultAsync(b, HoursAgo(3).AddMinutes(1), success: false, ms: null, error: "InternalError");

        Assert.True(await RollUpAsync() > 1);

        var hours = await RollupsAsync(RollupGranularity.Hour);
        Assert.Equal(51, hours.Count);
        var aHours = hours.Where(h => h.MonitorId == a).ToList();
        Assert.All(aHours, h => Assert.Equal((2, 2), (h.Total, h.Counted)));
        Assert.Equal(5, aHours.Sum(h => h.Failures));
        Assert.Equal(5, aHours.Sum(h => h.Errors.GetValueOrDefault("Timeout")));
        var bHour = hours.Single(h => h.MonitorId == b);
        Assert.Equal((1, 0, (double?)null, 1), (bHour.Total, bHour.Counted, bHour.UptimePercent, bHour.Errors["InternalError"]));

        var days = await RollupsAsync(RollupGranularity.Day);
        Assert.Equal(100, days.Where(d => d.MonitorId == a).Sum(d => d.Total));
        Assert.Equal(95, days.Where(d => d.MonitorId == a).Sum(d => d.Successes));
        Assert.All(days, d => Assert.Equal(RollupSchedule.DayOf(d.BucketStart), d.BucketStart));
        Assert.Equal(
            aHours.GroupBy(h => RollupSchedule.DayOf(h.BucketStart)).Select(g => g.Sum(h => h.LatencySumMs)),
            days.Where(d => d.MonitorId == a).Select(d => d.LatencySumMs));

        Assert.InRange(await WatermarkAsync() ?? default, Now.AddMinutes(-3), Now);
        Assert.Equal((string?)null, await SqlAsync("SELECT lease_owner FROM worker_jobs WHERE name = 'rollups'") as string);
    }

    [Fact]
    public async Task Running_again_changes_nothing()
    {
        var monitor = await NewMonitorAsync();
        for (var i = 0; i < 30; i++)
        {
            await AddResultAsync(monitor, HoursAgo(i % 5 + 1).AddMinutes(i), success: i % 7 != 0, ms: i * 37, error: i % 7 != 0 ? null : "Dns");
        }

        await RollUpAsync();
        var (hours, days) = (Describe(await RollupsAsync(RollupGranularity.Hour)), Describe(await RollupsAsync(RollupGranularity.Day)));
        await RollUpAsync();
        await SqlAsync("UPDATE worker_jobs SET watermark = NULL WHERE name = 'rollups'");
        await RollUpAsync();
        Assert.Equal(hours, Describe(await RollupsAsync(RollupGranularity.Hour)));
        Assert.Equal(days, Describe(await RollupsAsync(RollupGranularity.Day)));
        Assert.Equal(5L, await CountAsync("check_rollups WHERE granularity = 'Hour'"));
    }

    [Fact]
    public async Task Results_that_arrive_late_are_counted_by_the_next_run()
    {
        var monitor = await NewMonitorAsync();
        await AddResultAsync(monitor, Now.AddMinutes(-10));
        await RollUpAsync();
        var watermark = (await WatermarkAsync())!.Value;

        // Written after the run, with a time before its watermark.
        await AddResultAsync(monitor, watermark.AddMinutes(-1), success: false, error: "Timeout");
        FakeClock.Advance(TimeSpan.FromMinutes(1));
        await RollUpAsync();

        var hours = await RollupsAsync(RollupGranularity.Hour);
        Assert.Equal(2, hours.Sum(h => h.Total));
        Assert.Equal(1, hours.Sum(h => h.Failures));
        Assert.Equal(2, (await RollupsAsync(RollupGranularity.Day)).Sum(d => d.Total));
    }

    [Fact]
    public async Task Results_younger_than_the_settle_time_wait_for_the_next_run()
    {
        var monitor = await NewMonitorAsync();
        await AddResultAsync(monitor, Now.AddSeconds(-30));
        await RollUpAsync();
        Assert.Empty(await RollupsAsync(RollupGranularity.Hour));
        FakeClock.Advance(TimeSpan.FromMinutes(3));
        await RollUpAsync();
        Assert.Single(await RollupsAsync(RollupGranularity.Hour));
    }

    [Fact]
    public async Task A_run_does_at_most_its_batches_and_the_next_run_goes_on()
    {
        var monitor = await NewMonitorAsync();
        for (var hour = 1; hour <= 10; hour++)
        {
            await AddResultAsync(monitor, HoursAgo(hour).AddMinutes(1));
        }

        var settings = With(("Rollups:HoursPerBatch", "1"), ("Rollups:MaxBatchesPerRun", "3"));
        Assert.Equal(3, await RollUpAsync(settings));
        Assert.Equal(HoursAgo(10).AddHours(3), await WatermarkAsync());
        Assert.Equal(3, (await RollupsAsync(RollupGranularity.Hour)).Count);
        for (var run = 0; run < 3; run++)
        {
            await RollUpAsync(settings);
        }

        Assert.Equal(10, (await RollupsAsync(RollupGranularity.Hour)).Count);
    }

    [Theory]
    [InlineData("2026-12-05T14:30:00Z", "2026-12-05T14:31:00Z", 1)] // in the middle of an hour
    [InlineData("2026-12-05T14:59:59Z", "2026-12-05T15:00:01Z", 1)] // the runs on both sides of the hour, the watermarks before it
    [InlineData("2026-12-05T15:01:59Z", "2026-12-05T15:02:01Z", 2)] // the watermarks (start - Settle) on both sides of the hour
    [InlineData("2026-12-05T15:01:00Z", "2026-12-05T15:02:00Z", 1)] // the second watermark exactly on the hour
    [InlineData("2026-12-05T15:02:00Z", "2026-12-05T15:03:00Z", 1)] // the first watermark exactly on the hour
    [InlineData("2026-12-06T00:01:59Z", "2026-12-06T00:02:01Z", 2)] // the watermarks on both sides of midnight
    public async Task A_run_ends_when_it_has_caught_up_with_its_own_start(string firstRun, string secondRun, int batches)
    {
        var clock = UseFakeClock(DateTimeOffset.Parse(firstRun, CultureInfo.InvariantCulture));
        var monitor = await NewMonitorAsync();
        await AddResultAsync(monitor, HoursAgo(30));
        var settings = With(("Rollups:HoursPerBatch", "1"));
        var first = await RollUpAsync(settings);
        Assert.InRange(first, 30, 33);

        // Time goes on: the next run computes the trailing hour and the new minutes. Batches end at full hours, so that is one
        // batch, or two when the new minutes cross an hour (the CI failure of 2026-12-05 at 15:01 UTC, with the real clock).
        var second = DateTimeOffset.Parse(secondRun, CultureInfo.InvariantCulture);
        clock.SetUtcNow(second);
        Assert.Equal(batches, await RollUpAsync(settings));
        Assert.Equal(second - TimeSpan.FromMinutes(2), await WatermarkAsync());

        // Caught up: another run at the same time has nothing to do.
        Assert.Equal(0, await RollUpAsync(settings));
    }

    /// <summary>The end of a run is its start, read once: a clock that moves during the run must not keep it going.</summary>
    [Fact]
    public async Task A_run_ends_even_when_the_clock_moves_while_it_runs()
    {
        var clock = FakeClock;
        var monitor = await NewMonitorAsync();
        await AddResultAsync(monitor, HoursAgo(30));
        var settings = With(("Rollups:HoursPerBatch", "1"), ("Rollups:MaxBatchesPerRun", "50"));
        Assert.InRange(await RollUpAsync(settings), 30, 33);

        // Every read of the clock is a second later, as if every query took a second.
        clock.SetUtcNow(new DateTimeOffset(2026, 12, 5, 14, 40, 0, TimeSpan.Zero));
        clock.AutoAdvanceAmount = TimeSpan.FromSeconds(1);
        Assert.Equal(1, await RollUpAsync(settings));
    }

    [Fact]
    public async Task Only_one_worker_runs_at_a_time()
    {
        var monitor = await NewMonitorAsync();
        for (var hour = 1; hour <= 48; hour++)
        {
            await AddResultAsync(monitor, HoursAgo(hour).AddMinutes(1));
        }

        var nodes = Enumerable.Range(0, 4).Select(_ => NewNode(With(("Rollups:HoursPerBatch", "1")))).ToList();
        var done = await Task.WhenAll(nodes.Select(n => Task.Run(() => n.Services.GetRequiredService<RollupRun>().ExecuteAsync(Ct), Ct)));
        var logs = string.Join(" ; ", nodes.SelectMany(n => n.Logs.GetSnapshot()).Where(l => l.Category!.Contains("Rollup", StringComparison.Ordinal)).Select(l => l.Message + l.Exception?.GetType().Name));
        Assert.True(48 == (await RollupsAsync(RollupGranularity.Hour)).Count, $"done {string.Join(',', done)} watermark {await WatermarkAsync():O} logs {logs}");
        Assert.True(done.Count(d => d > 0) >= 1);
        Assert.Equal(48, (await RollupsAsync(RollupGranularity.Hour)).Sum(h => h.Total));
    }

    [Fact]
    public async Task A_held_job_is_left_alone_until_its_lease_ends()
    {
        var monitor = await NewMonitorAsync();
        await AddResultAsync(monitor, HoursAgo(2));
        await SqlAsync("UPDATE worker_jobs SET lease_owner = 'other', lease_until = @t WHERE name = 'rollups'", ("t", Now.AddMinutes(1)));
        Assert.Equal(0, await RollUpAsync());
        Assert.Empty(await RollupsAsync(RollupGranularity.Hour));
        FakeClock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await RollUpAsync() > 0);
        Assert.Single(await RollupsAsync(RollupGranularity.Hour));
    }

    [Fact]
    public async Task Every_rollup_belongs_to_the_organization_of_its_monitor()
    {
        var other = await NewOrganizationAsync();
        var (mine, theirs) = (await NewMonitorAsync(), await NewMonitorAsync(organization: other));
        await AddResultAsync(mine, HoursAgo(2));
        await AddResultAsync(theirs, HoursAgo(2), organization: other);
        await AddResultAsync(theirs, HoursAgo(2).AddMinutes(1), organization: other);
        await RollUpAsync();

        Assert.Equal([(mine, 1)], (await RollupsAsync(RollupGranularity.Hour)).Select(r => (r.MonitorId, r.Total)));
        Assert.Equal([(theirs, 2)], (await RollupsAsync(RollupGranularity.Hour, other)).Select(r => (r.MonitorId, r.Total)));
        Assert.Equal(0L, await CountAsync("check_rollups r JOIN monitors m ON m.id = r.monitor_id WHERE r.organization_id <> m.organization_id"));
    }

    [Fact]
    public async Task Without_results_nothing_happens()
    {
        Assert.Equal(0, await RollUpAsync());
        Assert.Null(await WatermarkAsync());
    }
}

[Collection(PostgresCollection.Name)]
public sealed class RetentionTests(PostgresFixture postgres) : AnalyticsTest(postgres)
{
    private Task UseFreePlanAsync(Guid? organization = null) =>
        SqlAsync("UPDATE organizations SET plan_id = @p WHERE id = @o", ("p", Plan.FreeId), ("o", organization ?? OrganizationId));

    [Fact]
    public async Task Raw_results_are_never_deleted_before_they_are_rolled_up()
    {
        await UseFreePlanAsync(); // 7 days
        var monitor = await NewMonitorAsync();
        await AddResultAsync(monitor, Now.AddDays(-20));
        await AddResultAsync(monitor, Now.AddDays(-10));
        await AddResultAsync(monitor, Now.AddDays(-1));

        // Nothing is rolled up yet: nothing raw goes, however old.
        await PurgeAsync();
        Assert.Equal(3L, await CountAsync("check_results"));

        // Rolled up only up to 15 days ago: only what is older than that, minus the trailing hour, may go.
        await SqlAsync("UPDATE worker_jobs SET watermark = @t WHERE name = 'rollups'", ("t", Now.AddDays(-15)));
        await PurgeAsync();
        Assert.Equal(2L, await CountAsync("check_results"));

        await RollUpAsync();
        var counts = await PurgeAsync();
        Assert.Equal(1L, await CountAsync("check_results"));
        Assert.Equal(1, counts["RawResults"]);
        Assert.Equal(1, (await RollupsAsync(RollupGranularity.Hour)).Count(h => h.BucketStart < Now.AddDays(-9)));
    }

    [Fact]
    public async Task The_raw_results_of_the_trailing_window_stay_also_when_the_plan_would_delete_them()
    {
        await UseFreePlanAsync();
        var monitor = await NewMonitorAsync();
        var watermark = Now.AddDays(-8);
        await AddResultAsync(monitor, watermark.AddMinutes(-30)); // older than the plan allows, but recomputed by the next run
        await AddResultAsync(monitor, RollupSchedule.HourOf(watermark.AddHours(-1)).AddMinutes(-1));
        await SqlAsync("UPDATE worker_jobs SET watermark = @t WHERE name = 'rollups'", ("t", watermark));
        await PurgeAsync();
        Assert.Equal(1L, await CountAsync("check_results"));
        Assert.True((bool)(await SqlAsync("SELECT checked_at > @t FROM check_results", ("t", watermark.AddHours(-2))))!);
    }

    [Fact]
    public async Task Each_organization_keeps_raw_results_as_long_as_its_plan_says()
    {
        var other = await NewOrganizationAsync(); // Pro: 30 days
        await UseFreePlanAsync(); // 7 days
        var (mine, theirs) = (await NewMonitorAsync(), await NewMonitorAsync(organization: other));
        await AddResultAsync(mine, Now.AddDays(-10));
        await AddResultAsync(theirs, Now.AddDays(-10), organization: other);
        await SqlAsync("UPDATE worker_jobs SET watermark = @t WHERE name = 'rollups'", ("t", Now));
        await PurgeAsync();
        Assert.Equal(0L, await CountAsync($"check_results WHERE monitor_id = '{mine}'"));
        Assert.Equal(1L, await CountAsync($"check_results WHERE monitor_id = '{theirs}'"));
    }

    [Fact]
    public async Task The_history_of_the_request_runner_is_kept_as_long_as_raw_results_of_the_plan()
    {
        var other = await NewOrganizationAsync(); // Pro: 30 days
        await UseFreePlanAsync(); // 7 days
        foreach (var (organization, days) in new[] { (OrganizationId, -8), (OrganizationId, -6), (other, -8) })
        {
            await SqlAsync(
                """
                INSERT INTO request_runs (id, organization_id, user_id, method, url, body_type, body_omitted, duration_ms, ran_at, headers)
                VALUES (gen_random_uuid(), @o, gen_random_uuid(), 'GET', 'https://example.com/', 'None', false, 1, @t, '[]')
                """,
                ("o", organization),
                ("t", Now.AddDays(days)));
        }

        // Not tied to the rollups: there is no watermark, and the history goes anyway.
        var counts = await PurgeAsync();

        Assert.Equal(1, counts["RequestRuns"]);
        Assert.Equal(1L, await CountAsync($"request_runs WHERE organization_id = '{OrganizationId}'"));
        Assert.Equal(1L, await CountAsync($"request_runs WHERE organization_id = '{other}'"));
    }

    [Fact]
    public async Task Deletes_go_in_batches_and_a_run_stops_after_its_batches()
    {
        await UseFreePlanAsync();
        var monitor = await NewMonitorAsync();
        for (var i = 0; i < 25; i++)
        {
            await AddResultAsync(monitor, Now.AddDays(-10).AddMinutes(i));
        }

        await SqlAsync("UPDATE worker_jobs SET watermark = @t WHERE name = 'rollups'", ("t", Now));
        var settings = With(("Retention:BatchSize", "10"), ("Retention:MaxBatchesPerTarget", "2"));
        Assert.Equal(20, (await PurgeAsync(settings))["RawResults"]);
        Assert.Equal(5L, await CountAsync("check_results"));
        Assert.Equal(5, (await PurgeAsync(settings))["RawResults"]);
        Assert.Equal(0, (await PurgeAsync(settings))["RawResults"]);
    }

    [Fact]
    public async Task A_dry_run_counts_and_deletes_nothing()
    {
        await UseFreePlanAsync();
        var monitor = await NewMonitorAsync();
        await AddResultAsync(monitor, Now.AddDays(-10));
        await AddResultAsync(monitor, Now.AddDays(-10).AddMinutes(1));
        await SqlAsync("UPDATE worker_jobs SET watermark = @t WHERE name = 'rollups'", ("t", Now));
        var node = NewNode(With(("Retention:DryRun", "true")));
        var counts = await node.Services.GetRequiredService<RetentionRun>().ExecuteAsync(Ct);
        Assert.Equal(2, counts["RawResults"]);
        Assert.Equal(2L, await CountAsync("check_results"));
        Assert.Contains(node.Logs.GetSnapshot(), l => l.Message.Contains("RawResults: 2 rows would be deleted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rollups_deliveries_incidents_and_tokens_have_their_own_ages()
    {
        var monitor = await NewMonitorAsync();
        await SqlAsync(
            """
            INSERT INTO check_rollups (monitor_id, organization_id, granularity, bucket_start, total, counted, successes, failures, latency_count, latency_sum_ms, updated_at, errors, histogram)
            SELECT @m, @o, g, t, 1, 1, 1, 0, 0, 0, now(), '{}', '{}'
            FROM (VALUES ('Hour', @old_hour), ('Hour', @new_hour), ('Day', @old_day), ('Day', @new_day)) AS v(g, t)
            """,
            ("m", monitor), ("o", OrganizationId), ("old_hour", HoursAgo(24 * 91)), ("new_hour", HoursAgo(24 * 89)),
            ("old_day", RollupSchedule.DayOf(Now.AddDays(-401))), ("new_day", RollupSchedule.DayOf(Now.AddDays(-399))));
        await SqlAsync(
            """
            WITH old AS (INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, resolved_at, cause, failed_checks)
                         VALUES (gen_random_uuid(), @o, @m, 'Resolved', @t401, @t401, 'Timeout', 1) RETURNING id),
                 young AS (INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, resolved_at, cause, failed_checks)
                         VALUES (gen_random_uuid(), @o, @m, 'Resolved', @t399, @t399, 'Timeout', 1) RETURNING id),
                 open AS (INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, cause, failed_checks)
                         VALUES (gen_random_uuid(), @o, @m, 'Open', @t401, 'Timeout', 1) RETURNING id)
            INSERT INTO alert_deliveries (id, organization_id, incident_id, recipient_user_id, event, payload, status, attempts, next_attempt_at, created_at)
            SELECT gen_random_uuid(), @o, young.id, gen_random_uuid(), e, '{}', s, 1, now(), c
            FROM young, (VALUES ('Opened', 'Sent', @t31), ('Resolved', 'Dead', @t31), ('Opened', 'Failed', @t31), ('Resolved', 'Sent', @t29),
                                ('Test', 'Sent', @t8), ('Test', 'Sent', @t6), ('Test', 'Pending', @t8)) AS v(e, s, c)
            """,
            ("o", OrganizationId), ("m", monitor), ("t401", Now.AddDays(-401)), ("t399", Now.AddDays(-399)),
            ("t31", Now.AddDays(-31)), ("t29", Now.AddDays(-29)), ("t8", Now.AddDays(-8)), ("t6", Now.AddDays(-6)));
        await SqlAsync("UPDATE alert_deliveries SET recipient_user_id = NULL WHERE event = 'Test'"); // a test belongs to an incident here only for the constraint

        var counts = await PurgeAsync();

        Assert.Equal((1, 1), (counts["HourlyRollups"], counts["DailyRollups"]));
        Assert.Equal(2L, await CountAsync("check_rollups"));
        Assert.Equal(1, counts["ResolvedIncidents"]);
        Assert.Equal("Open,Resolved", await SqlAsync("SELECT string_agg(status, ',' ORDER BY status) FROM incidents"));
        Assert.Equal((2, 1), (counts["TerminalDeliveries"], counts["TestDeliveries"]));
        Assert.Equal(
            "Opened Failed,Resolved Sent,Test Pending,Test Sent",
            await SqlAsync("SELECT string_agg(event || ' ' || status, ',' ORDER BY event, status) FROM alert_deliveries"));
    }

    [Fact]
    public async Task Expired_tokens_and_old_unconfirmed_accounts_go()
    {
        async Task<Guid> UserAsync(bool confirmed, int daysAgo)
        {
            var id = Guid.CreateVersion7();
            await SqlAsync(
                """
                INSERT INTO users (id, display_name, is_platform_admin, created_at, user_name, normalized_user_name, email, normalized_email, email_confirmed,
                                   phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count)
                VALUES (@id, 'U', false, @c, @e, upper(@e), @e, upper(@e), @confirmed, false, false, true, 0)
                """,
                ("id", id), ("c", Now.AddDays(-daysAgo)), ("e", $"u{id:N}@example.com"), ("confirmed", confirmed));
            return id;
        }

        async Task<Guid> SoleOrganizationAsync(Guid user, bool withMonitor)
        {
            var organization = await NewOrganizationAsync();
            await SqlAsync("INSERT INTO organization_members (organization_id, user_id, role, joined_at) VALUES (@o, @u, 'Owner', now())", ("o", organization), ("u", user));
            if (withMonitor)
            {
                await NewMonitorAsync(organization: organization);
            }

            return organization;
        }

        var (old, young, confirmed, busy) = (await UserAsync(false, 20), await UserAsync(false, 5), await UserAsync(true, 400), await UserAsync(false, 20));
        var empty = await SoleOrganizationAsync(old, withMonitor: false);
        var full = await SoleOrganizationAsync(busy, withMonitor: true);
        foreach (var (user, expires) in new[] { (confirmed, Now.AddDays(-3)), (confirmed, Now.AddDays(5)) })
        {
            await SqlAsync(
                """
                INSERT INTO refresh_tokens (id, user_id, family_id, token_hash, created_at, family_created_at, expires_at)
                VALUES (gen_random_uuid(), @u, gen_random_uuid(), md5(random()::text), now(), now(), @x)
                """,
                ("u", user), ("x", expires));
        }

        var counts = await PurgeAsync();

        Assert.Equal((1, 1), (counts["RefreshTokens"], counts["UnconfirmedAccounts"]));
        Assert.Equal(0L, await CountAsync($"users WHERE id = '{old}'"));
        Assert.Equal(0L, await CountAsync($"organizations WHERE id = '{empty}'"));
        Assert.Equal(3L, await CountAsync($"users WHERE id IN ('{young}', '{confirmed}', '{busy}')"));
        Assert.Equal(1L, await CountAsync($"organizations WHERE id = '{full}'"));
    }

    [Fact]
    public async Task Only_one_worker_purges_at_a_time()
    {
        await SqlAsync("UPDATE worker_jobs SET lease_owner = 'other', lease_until = @t WHERE name = 'retention'", ("t", Now.AddMinutes(1)));
        Assert.Empty(await PurgeAsync());
        FakeClock.Advance(TimeSpan.FromMinutes(2));
        Assert.NotEmpty(await PurgeAsync());
    }

    [Fact]
    public async Task Parallel_runs_delete_each_row_once_and_leave_the_rest()
    {
        await UseFreePlanAsync();
        var monitor = await NewMonitorAsync();
        for (var i = 0; i < 40; i++)
        {
            await AddResultAsync(monitor, Now.AddDays(-10).AddMinutes(i));
        }

        await AddResultAsync(monitor, Now.AddDays(-1));
        await SqlAsync("UPDATE worker_jobs SET watermark = @t WHERE name = 'rollups'", ("t", Now));
        var settings = With(("Retention:BatchSize", "7"), ("Retention:Lease", "00:00:10"));
        var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => PurgeAsync(settings), Ct)));
        while ((await PurgeAsync(settings)).GetValueOrDefault("RawResults") > 0)
        {
        }

        Assert.Equal(1L, await CountAsync("check_results"));
    }
}
