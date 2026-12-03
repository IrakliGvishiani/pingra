using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pingra.Domain.Organizations;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Worker;
using Pingra.Worker.Analytics;

namespace Pingra.Integration.Tests.ScaleCheck;

/// <summary>
/// About 360,000 results on a throwaway database: how long the rollups take, and what the main queries do. Runs only with
/// PINGRA_SCALE=1, alone. The rows are made by PostgreSQL itself in chunks of one organization (36,000 rows), and free memory is read before each chunk: below
/// 900 MB the check stops. Writes its findings
/// to PINGRA_SCALE_REPORT (a file) for docs/scale-check.md.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ScaleCheckTests(PostgresFixture postgres) : CheckEngineTest(postgres)
{
    private const int Organizations = 10;
    private const int MonitorsPerOrganization = 25;
    private const int Days = 3;
    private const int MinutesBetweenChecks = 3;

    private readonly StringBuilder _report = new();

    [Fact]
    public async Task Rollups_and_queries_at_scale()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PINGRA_SCALE") == "1", "Set PINGRA_SCALE=1 to run the scale check.");
        var watch = Stopwatch.StartNew();
        await SeedAsync();
        Note($"Seeded {await CountAsync("check_results"):N0} results for {Organizations * MonitorsPerOrganization} monitors in {watch.Elapsed.TotalSeconds:N0} s");
        await SqlAsync("VACUUM ANALYZE check_results");

        var (organization, monitor) = await PickAsync();
        await ExplainAsync("Results page of one monitor", $"SELECT * FROM check_results WHERE monitor_id = '{monitor}' ORDER BY checked_at DESC, id DESC LIMIT 20");
        await ExplainAsync("Raw statistics of 24 h", $"SELECT success, response_ms, error_type FROM check_results WHERE monitor_id = '{monitor}' AND checked_at >= now() - interval '24 hours' ORDER BY checked_at DESC LIMIT 20000");
        await ExplainAsync("Rollup source: one organization, 6 hours", $"SELECT monitor_id, checked_at, success, response_ms, error_type FROM check_results WHERE organization_id = '{organization}' AND checked_at >= now() - interval '30 hours' AND checked_at < now() - interval '24 hours'");
        await ExplainAsync("Retention: one batch of one organization", $"SELECT id FROM check_results WHERE organization_id = '{organization}' AND checked_at < now() - interval '2 days' ORDER BY checked_at LIMIT 5000");

        var node = NewNode(new()
        {
            ["Rollups:Settle"] = "00:02:00",
            ["Rollups:HoursPerBatch"] = "6",
            ["Rollups:MaxBatchesPerRun"] = "1000",
        });
        watch.Restart();
        var batches = await node.Services.GetRequiredService<RollupRun>().ExecuteAsync(Ct);
        Note($"Backfill: {batches} batches in {watch.Elapsed.TotalSeconds:N1} s, {await CountAsync("check_rollups WHERE granularity = 'Hour'"):N0} hourly and {await CountAsync("check_rollups WHERE granularity = 'Day'"):N0} daily rollups");
        watch.Restart();
        Time.Offset += TimeSpan.FromMinutes(5);
        await node.Services.GetRequiredService<RollupRun>().ExecuteAsync(Ct);
        Note($"A regular run afterwards (trailing hour and 5 new minutes): {watch.Elapsed.TotalMilliseconds:N0} ms");

        await SqlAsync("VACUUM ANALYZE check_rollups");
        await ExplainAsync("Hourly rollups of one monitor, 7 days", $"SELECT * FROM check_rollups WHERE monitor_id = '{monitor}' AND granularity = 'Hour' AND bucket_start >= now() - interval '7 days' ORDER BY bucket_start");
        await ExplainAsync("Daily rollups of one monitor, 90 days", $"SELECT * FROM check_rollups WHERE monitor_id = '{monitor}' AND granularity = 'Day' AND bucket_start >= now() - interval '90 days' ORDER BY bucket_start");
        await ExplainAsync("Daily rollups of one organization, 90 days", $"SELECT monitor_id, bucket_start, counted, successes FROM check_rollups WHERE organization_id = '{organization}' AND granularity = 'Day' AND bucket_start >= now() - interval '90 days'");

        watch.Restart();
        await SqlAsync("UPDATE organizations SET plan_id = @p", ("p", Plan.FreeId));
        await SqlAsync("UPDATE plans SET raw_retention_days = 2 WHERE id = @p", ("p", Plan.FreeId));
        var counts = await NewNode(new() { ["Retention:PauseBetweenBatches"] = "00:00:00", ["Retention:MaxBatchesPerTarget"] = "1000" })
            .Services.GetRequiredService<RetentionRun>().ExecuteAsync(Ct);
        Note($"Retention of everything older than 2 days: {counts["RawResults"]:N0} rows in {watch.Elapsed.TotalSeconds:N1} s");

        await WriteReportAsync();

        Assert.True(batches > 0);
    }

    private const int MinimumFreeMb = 900;

    private async Task WriteReportAsync()
    {
        var file = Environment.GetEnvironmentVariable("PINGRA_SCALE_REPORT");
        if (!string.IsNullOrEmpty(file))
        {
            await File.WriteAllTextAsync(file, _report.ToString(), Ct);
        }
    }

    /// <summary>Free physical memory of the machine, in MB.</summary>
    private static long FreeMemoryMb()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatus { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref status) ? (long)(status.AvailablePhysical / (1024 * 1024)) : long.MaxValue;
        }

        var line = File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemAvailable:", StringComparison.Ordinal));
        return line is null ? long.MaxValue : long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], System.Globalization.CultureInfo.InvariantCulture) / 1024;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    private void Note(string line) => _report.AppendLine(line).AppendLine();

    /// <summary>In chunks of one organization each, inside PostgreSQL.</summary>
    private async Task SeedAsync()
    {
        var start = Now.AddDays(-Days);
        for (var o = 0; o < Organizations; o++)
        {
            var free = FreeMemoryMb();
            Note($"Chunk {o + 1} of {Organizations}: {free} MB free before it");
            if (free < MinimumFreeMb)
            {
                await WriteReportAsync();
                Assert.Fail($"Stopped before chunk {o + 1}: {free} MB free, below {MinimumFreeMb} MB.");
            }

            var organization = await NewOrganizationAsync();
            await SqlAsync(
                $"""
                INSERT INTO monitors (id, organization_id, name, url, method, headers, expected_status, interval_seconds, timeout_seconds,
                                      failure_threshold, recovery_threshold, is_paused, state, consecutive_failures, consecutive_successes,
                                      next_run_at, settings_version, created_at, updated_at)
                SELECT gen_random_uuid(), @o, 'M' || g, 'https://example.com/' || g, 'GET', '[]', '200-299', 300, 10, 3, 2, true, 'Up', 0, 0,
                       now() + interval '1 year', 1, now(), now()
                FROM generate_series(1, {MonitorsPerOrganization}) AS g
                """,
                ("o", organization));
            await SqlAsync(
                $"""
                INSERT INTO check_results (monitor_id, organization_id, checked_at, success, status_code, response_ms, error_type, worker_id)
                SELECT m.id, m.organization_id, t, r > 0.02, CASE WHEN r > 0.02 THEN 200 ELSE 503 END,
                       (20 + 400 * random() * random())::int, CASE WHEN r > 0.02 THEN NULL ELSE 'UnexpectedStatus' END, 'seed'
                FROM monitors m
                CROSS JOIN generate_series(@start, now(), interval '{MinutesBetweenChecks} minutes') AS t
                CROSS JOIN LATERAL (SELECT random() AS r) AS x
                WHERE m.organization_id = @o
                """,
                ("o", organization),
                ("start", start));
        }
    }

    private async Task<(Guid Organization, Guid Monitor)> PickAsync()
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT organization_id, id FROM monitors ORDER BY id LIMIT 1", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        return (reader.GetGuid(0), reader.GetGuid(1));
    }

    private async Task ExplainAsync(string title, string sql)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"EXPLAIN (ANALYZE, BUFFERS, COSTS OFF) {sql}", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var plan = new StringBuilder();
        while (await reader.ReadAsync(Ct))
        {
            plan.AppendLine(reader.GetString(0));
        }

        Note($"### {title}\n\n```\n{plan.ToString().TrimEnd()}\n```");
    }
}
