using System.Net;
using System.Text.Json;
using Pingra.Domain.Analytics;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Monitors;

namespace Pingra.Integration.Tests.Analytics;

[Collection(AccountsCollection.Name)]
public sealed class ChartApiTests(AccountsFixture fixture) : MonitorsTest(fixture)
{
    private DateTimeOffset Now => Fixture.Time.GetUtcNow();

    private async Task<(TestUser Owner, Guid Org, string Monitor)> SeedAsync()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        return (owner, org, Id(await CreateAsync(org, owner)));
    }

    private Task AddResultAsync(Guid org, string monitor, DateTimeOffset at, bool success = true, int? ms = 100, string? error = null) => SqlAsync(
        "INSERT INTO check_results (monitor_id, organization_id, checked_at, success, response_ms, error_type, worker_id) VALUES (@m, @o, @t, @s, @ms, @e, 'w')",
        ("m", Guid.Parse(monitor)), ("o", org), ("t", at), ("s", success), ("ms", (object?)ms ?? DBNull.Value), ("e", (object?)error ?? DBNull.Value));

    /// <summary>A rollup row as the Worker writes it: one latency of <paramref name="ms"/> for each counted check.</summary>
    private Task AddRollupAsync(Guid org, string monitor, string granularity, DateTimeOffset start, int counted, int successes, int ms)
    {
        var histogram = new int[LatencyHistogram.BucketCount];
        histogram[LatencyHistogram.BucketOf(ms)] = counted;
        return SqlAsync(
            """
            INSERT INTO check_rollups (monitor_id, organization_id, granularity, bucket_start, total, counted, successes, failures,
                                       latency_count, latency_sum_ms, latency_min_ms, latency_max_ms, updated_at, errors, histogram)
            VALUES (@m, @o, @g, @t, @c, @c, @s, @c - @s, @c, @c * @ms, @ms, @ms, now(), '{}', @h)
            """,
            ("m", Guid.Parse(monitor)), ("o", org), ("g", granularity), ("t", start), ("c", counted), ("s", successes), ("ms", ms), ("h", histogram));
    }

    private static string Chart(Guid org, string monitor, string query = "") => $"{Root(org)}/{monitor}/chart{query}";

    private static string Iso(DateTimeOffset time) => Uri.EscapeDataString(time.ToString("O"));

    private static List<JsonElement> Points(ApiResponse response) => [.. response.Json.GetProperty("points").EnumerateArray()];

    [Fact]
    public async Task The_last_24_hours_come_from_raw_results_in_five_minute_buckets()
    {
        var (owner, org, monitor) = await SeedAsync();
        // On purpose the worst case: "now" 4:40 into a five-minute bucket. Forward only, like every move of the shared clock.
        var step = TimeSpan.FromMinutes(5).Ticks;
        var target = (TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(40)).Ticks;
        Fixture.Time.Offset += TimeSpan.FromTicks((target - (Now.UtcTicks % step) + step) % step);

        // Inside one bucket, counted from its start: offsets from "now" would cross a bucket edge in some minutes.
        var twentyAgo = Now.AddMinutes(-20);
        var slot = new DateTimeOffset(twentyAgo.UtcTicks - (twentyAgo.UtcTicks % step), TimeSpan.Zero);
        await AddResultAsync(org, monitor, slot.AddMinutes(1), ms: 100);
        await AddResultAsync(org, monitor, slot.AddMinutes(1).AddSeconds(30), success: false, ms: 300, error: "UnexpectedStatus");
        await AddResultAsync(org, monitor, slot.AddMinutes(2), success: false, ms: null, error: "InternalError");
        await AddResultAsync(org, monitor, Now.AddDays(-2)); // before the range

        var chart = await GetAsync(Chart(org, monitor), owner);

        Assert.Equal(HttpStatusCode.OK, chart.Status);
        Assert.Equal("from,incidents,incidentsTruncated,points,resolution,stepSeconds,summary,to", string.Join(',', chart.Json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));
        Assert.Equal(("Raw", 300), (chart.Text("resolution"), chart.Json.GetProperty("stepSeconds").GetInt32()));
        var points = Points(chart);
        Assert.InRange(points.Count, 288, 289);
        var withData = points.Where(p => p.GetProperty("checks").GetInt32() > 0).ToList();
        var bucket = Assert.Single(withData);
        Assert.Equal((2, 1, 50.0, 200.0), (bucket.GetProperty("checks").GetInt32(), bucket.GetProperty("failures").GetInt32(), bucket.GetProperty("uptimePercent").GetDouble(), bucket.GetProperty("averageMs").GetDouble()));

        // Honest gaps: buckets without counted checks have no figures at all, not zeros.
        var empty = points.First(p => p.GetProperty("checks").GetInt32() == 0);
        Assert.All(new[] { "uptimePercent", "averageMs", "p50Ms", "p95Ms", "p99Ms" }, name => Assert.Equal(JsonValueKind.Null, empty.GetProperty(name).ValueKind));

        var summary = chart.Json.GetProperty("summary");
        Assert.Equal((2, 1, 50.0, 100, 300), (summary.GetProperty("checks").GetInt32(), summary.GetProperty("failures").GetInt32(), summary.GetProperty("uptimePercent").GetDouble(), summary.GetProperty("p50Ms").GetInt32(), summary.GetProperty("p99Ms").GetInt32()));
    }

    [Theory]
    [InlineData("7d", "Hour", 3600)]
    [InlineData("30d", "Day", 86400)]
    [InlineData("90d", "Day", 86400)]
    public async Task Longer_ranges_come_from_rollups(string range, string resolution, int step)
    {
        var (owner, org, monitor) = await SeedAsync();
        // Each bucket is computed once: the expectation must not read the clock again after midnight.
        var hour = RollupSchedule.HourOf(Now).AddHours(-5);
        var day = RollupSchedule.DayOf(Now).AddDays(-3);
        await AddRollupAsync(org, monitor, "Hour", hour, counted: 10, successes: 9, ms: 120);
        await AddRollupAsync(org, monitor, "Day", day, counted: 100, successes: 99, ms: 80);
        await AddResultAsync(org, monitor, Now.AddMinutes(-3), success: false, error: "Timeout"); // raw results are not read

        var chart = await GetAsync(Chart(org, monitor, $"?range={range}"), owner);

        Assert.Equal((resolution, step), (chart.Text("resolution"), chart.Json.GetProperty("stepSeconds").GetInt32()));
        var points = Points(chart);
        Assert.InRange(points.Count, 1, ChartPlan.MaxPoints);
        var filled = Assert.Single(points, p => p.GetProperty("checks").GetInt32() > 0);
        var expected = resolution == "Hour" ? (hour, 10, 90.0, 120) : (day, 100, 99.0, 80);
        Assert.Equal(expected, (filled.GetProperty("start").GetDateTimeOffset(), filled.GetProperty("checks").GetInt32(), filled.GetProperty("uptimePercent").GetDouble(), filled.GetProperty("p95Ms").GetInt32()));
    }

    [Theory]
    [InlineData(47, "Raw")]
    [InlineData(49, "Hour")]
    [InlineData(24 * 12 - 1, "Hour")] // the exact limit is a domain test: the query string can move times by fractions
    [InlineData(24 * 12 + 1, "Day")]
    public async Task Custom_periods_switch_resolution_at_the_documented_lengths(int hours, string resolution)
    {
        var (owner, org, monitor) = await SeedAsync();
        var chart = await GetAsync(Chart(org, monitor, $"?from={Iso(Now.AddHours(-hours))}&to={Iso(Now)}"), owner);
        Assert.Equal(HttpStatusCode.OK, chart.Status);
        Assert.Equal(resolution, chart.Text("resolution"));
        Assert.InRange(Points(chart).Count, 1, ChartPlan.MaxPoints);
    }

    [Fact]
    public async Task A_short_period_long_ago_uses_rollups_because_raw_results_are_gone()
    {
        var (owner, org, monitor) = await SeedAsync();
        var start = RollupSchedule.HourOf(Now).AddDays(-20);
        await AddRollupAsync(org, monitor, "Hour", start, counted: 4, successes: 4, ms: 50);
        var chart = await GetAsync(Chart(org, monitor, $"?from={Iso(start)}&to={Iso(start.AddHours(3))}"), owner);
        Assert.Equal(("Hour", 3), (chart.Text("resolution"), Points(chart).Count));
        Assert.Equal(4, chart.Json.GetProperty("summary").GetProperty("checks").GetInt32());
    }

    [Fact]
    public async Task An_empty_range_has_every_bucket_and_no_figures()
    {
        var (owner, org, monitor) = await SeedAsync();
        var chart = await GetAsync(Chart(org, monitor, "?range=7d"), owner);
        var points = Points(chart);
        Assert.InRange(points.Count, 168, 169);
        Assert.All(points, p => Assert.Equal((0, JsonValueKind.Null), (p.GetProperty("checks").GetInt32(), p.GetProperty("uptimePercent").ValueKind)));
        var summary = chart.Json.GetProperty("summary");
        Assert.Equal((0, JsonValueKind.Null, JsonValueKind.Null), (summary.GetProperty("checks").GetInt32(), summary.GetProperty("uptimePercent").ValueKind, summary.GetProperty("p95Ms").ValueKind));
        Assert.Empty(chart.Json.GetProperty("incidents").EnumerateArray());
    }

    [Fact]
    public async Task Incidents_that_overlap_the_range_are_marked()
    {
        var (owner, org, monitor) = await SeedAsync();
        async Task AddIncident(int startedHoursAgo, int? resolvedHoursAgo) => await SqlAsync(
            "INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, resolved_at, cause, failed_checks) VALUES (gen_random_uuid(), @o, @m, @s, @a, @r, 'Timeout', 1)",
            ("o", org), ("m", Guid.Parse(monitor)), ("s", resolvedHoursAgo is null ? "Open" : "Resolved"), ("a", Now.AddHours(-startedHoursAgo)),
            ("r", resolvedHoursAgo is { } r ? Now.AddHours(-r) : DBNull.Value));
        await AddIncident(30, 25); // ended before the range
        await AddIncident(26, 23); // reaches into it
        await AddIncident(2, null); // open

        var incidents = (await GetAsync(Chart(org, monitor), owner)).Json.GetProperty("incidents").EnumerateArray().ToList();
        Assert.Equal(2, incidents.Count);
        Assert.Equal(JsonValueKind.Null, incidents[0].GetProperty("resolvedAt").ValueKind);
        Assert.Equal("Timeout", incidents[1].GetProperty("cause").GetString());
    }

    [Theory]
    [InlineData("?range=1y", "invalid_value")]
    [InlineData("?range=24h&from=2026-01-01T00:00:00Z&to=2026-01-02T00:00:00Z", "invalid_value")]
    [InlineData("?from=2026-01-01T00:00:00Z", "required")]
    [InlineData("?from=2026-01-02T00:00:00Z&to=2026-01-01T00:00:00Z", "invalid_value")]
    [InlineData("?from=2025-01-01T00:00:00Z&to=2026-01-01T00:00:00Z", "out_of_range")]
    public async Task Wrong_periods_are_refused_with_stable_codes(string query, string code)
    {
        var (owner, org, monitor) = await SeedAsync();
        var response = await GetAsync(Chart(org, monitor, query), owner);
        AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Contains($"\"code\":\"{code}\"", response.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Charts_of_another_organization_do_not_exist()
    {
        var (victim, victimOrg, victimMonitor) = await SeedAsync();
        await AddResultAsync(victimOrg, victimMonitor, Now.AddMinutes(-5));
        var (attacker, org, monitor) = await SeedAsync();

        AssertProblem(await GetAsync(Chart(org, victimMonitor), attacker), HttpStatusCode.NotFound, "monitor_not_found");
        AssertProblem(await GetAsync(Chart(victimOrg, victimMonitor), attacker), HttpStatusCode.NotFound, "not_found");

        // A row of another organization for the own monitor (cannot happen) is not read either.
        await AddResultAsync(victimOrg, monitor, Now.AddMinutes(-5));
        await AddRollupAsync(victimOrg, monitor, "Hour", RollupSchedule.HourOf(Now).AddHours(-3), 5, 5, 10);
        Assert.Equal(0, (await GetAsync(Chart(org, monitor), attacker)).Json.GetProperty("summary").GetProperty("checks").GetInt32());
        Assert.Equal(0, (await GetAsync(Chart(org, monitor, "?range=7d"), attacker)).Json.GetProperty("summary").GetProperty("checks").GetInt32());
        var summary = await GetAsync($"{Orgs}/{org}/chart-summary?range=7d", attacker);
        Assert.Equal(0, summary.Json.GetProperty("summary").GetProperty("checks").GetInt32());
        Assert.Equal([monitor], summary.Json.GetProperty("monitors").EnumerateArray().Select(m => m.GetProperty("id").GetString()));
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Member")]
    public async Task Every_member_reads_charts(string role)
    {
        var (owner, org, monitor) = await SeedAsync();
        var user = await NewMemberAsync(org, owner, role);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(Chart(org, monitor), user)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Orgs}/{org}/chart-summary", user)).Status);
    }

    [Fact]
    public async Task The_organization_summary_adds_up_all_monitors_and_lists_each()
    {
        var (owner, org, a) = await SeedAsync();
        var b = Id(await CreateAsync(org, owner, Valid("Beta")));
        var c = Id(await CreateAsync(org, owner, Valid("Gamma")));
        var hour = RollupSchedule.HourOf(Now).AddHours(-2);
        await AddRollupAsync(org, a, "Hour", hour, counted: 10, successes: 10, ms: 100);
        await AddRollupAsync(org, b, "Hour", hour, counted: 10, successes: 5, ms: 300);
        await SqlAsync(
            "INSERT INTO incidents (id, organization_id, monitor_id, status, started_at, cause, failed_checks) VALUES (gen_random_uuid(), @o, @m, 'Open', @a, 'Timeout', 1)",
            ("o", org), ("m", Guid.Parse(b)), ("a", Now.AddHours(-1)));

        var summary = await GetAsync($"{Orgs}/{org}/chart-summary", owner);

        Assert.Equal(("Hour", 1), (summary.Text("resolution"), summary.Json.GetProperty("incidents").GetInt32()));
        var total = summary.Json.GetProperty("summary");
        Assert.Equal((20, 5, 75.0), (total.GetProperty("checks").GetInt32(), total.GetProperty("failures").GetInt32(), total.GetProperty("uptimePercent").GetDouble()));
        Assert.Equal(
            ["API 10 100", "Beta 10 50", "Gamma 0 null"],
            summary.Json.GetProperty("monitors").EnumerateArray().Select(m =>
                $"{m.GetProperty("name").GetString()} {m.GetProperty("checks").GetInt32()} {(m.GetProperty("uptimePercent").ValueKind == JsonValueKind.Null ? "null" : m.GetProperty("uptimePercent").GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture))}"));
        Assert.Equal("Day", (await GetAsync($"{Orgs}/{org}/chart-summary?range=90d", owner)).Text("resolution"));
        _ = c;
    }
}
