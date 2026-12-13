using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Persistence;

/// <summary>
/// What the policies cost (ADR 0020): the hot queries keep their index plans, and the planned cost stays close to the same query
/// with the tenant written into it by hand. Timings are noted, not asserted. PINGRA_RLS_REPORT=&lt;file&gt; writes the numbers.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class RowLevelSecurityCostTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const int ResultsPerMonitor = 20_000;
    private const int MonitorsPerOrganization = 5;

    private readonly Guid _a = Guid.CreateVersion7();
    private readonly Guid _b = Guid.CreateVersion7();
    private readonly StringBuilder _report = new();
    private string _owner = string.Empty;
    private Guid _monitor;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _owner = await postgres.NewTestDatabaseAsync(Ct);
        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder.UsePingraPostgres(_owner);
        await using (var db = new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation()))
        {
            await db.Database.MigrateAsync(Ct);
        }

        await using var connection = new NpgsqlConnection(_owner);
        await connection.OpenAsync(Ct);
        foreach (var org in new[] { _a, _b })
        {
            await using var command = new NpgsqlCommand(
                $"""
                INSERT INTO organizations (id, name, slug, plan_id, created_at) VALUES (@o, 'Org', 'org-' || replace(@o::text, '-', ''), @plan, now());
                INSERT INTO monitors (id, organization_id, name, url, method, headers, expected_status, interval_seconds, timeout_seconds,
                                      failure_threshold, recovery_threshold, is_paused, state, consecutive_failures, consecutive_successes,
                                      next_run_at, settings_version, created_at, updated_at)
                SELECT gen_random_uuid(), @o, 'M' || g, 'https://example.com/', 'GET', '[]', '200-299', 300, 10, 3, 2, false, 'Up', 0, 0,
                       now(), 1, now(), now()
                FROM generate_series(1, {MonitorsPerOrganization}) g;
                INSERT INTO check_results (monitor_id, organization_id, checked_at, success, worker_id)
                SELECT m.id, m.organization_id, now() - make_interval(mins => g), true, 'seed'
                FROM monitors m CROSS JOIN generate_series(1, {ResultsPerMonitor}) g WHERE m.organization_id = @o;
                """,
                connection);
            command.Parameters.AddWithValue("o", org);
            command.Parameters.AddWithValue("plan", Plan.ProId);
            command.CommandTimeout = 300;
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using (var analyze = new NpgsqlCommand("ANALYZE; SELECT id FROM monitors WHERE organization_id = @a LIMIT 1", connection))
        {
            analyze.Parameters.AddWithValue("a", _a);
            _monitor = (Guid)(await analyze.ExecuteScalarAsync(Ct))!;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Environment.GetEnvironmentVariable("PINGRA_RLS_REPORT") is { Length: > 0 } file)
        {
            await File.AppendAllTextAsync(file, _report.ToString());
        }
    }

    /// <summary>The plan of a query: as the owner with the tenant by hand, and as the application under the policies.</summary>
    private async Task<(QueryPlan Owner, QueryPlan App)> CompareAsync(string name, string ownerSql, string appSql)
    {
        var owner = await ExplainAsync(_owner, ownerSql, tenant: null);
        var app = await ExplainAsync(PostgresFixture.AppConnectionString(_owner), appSql, tenant: _a);
        _report.AppendLine(CultureInfo.InvariantCulture,
            $"{name}: owner cost {owner.Cost:0.##} {owner.Milliseconds:0.###} ms [{owner.Nodes}] | app cost {app.Cost:0.##} {app.Milliseconds:0.###} ms [{app.Nodes}]");
        return (owner, app);
    }

    private async Task<QueryPlan> ExplainAsync(string connectionString, string sql, Guid? tenant)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        if (tenant is { } id)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('pingra.tenant_id', @t, false)", connection);
            set.Parameters.AddWithValue("t", id.ToString());
            await set.ExecuteNonQueryAsync(Ct);
        }

        // Warm once, then measure.
        for (var i = 0; i < 2; i++)
        {
            await using var warm = new NpgsqlCommand(sql, connection);
            Bind(warm);
            await using var reader = await warm.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
            }
        }

        await using var command = new NpgsqlCommand($"EXPLAIN (ANALYZE, FORMAT JSON) {sql}", connection);
        Bind(command);
        using var json = JsonDocument.Parse((string)(await command.ExecuteScalarAsync(Ct))!);
        var root = json.RootElement[0];
        var plan = root.GetProperty("Plan");
        return new QueryPlan(plan.GetProperty("Total Cost").GetDouble(), root.GetProperty("Execution Time").GetDouble(), string.Join(" > ", Nodes(plan)));
    }

    private void Bind(NpgsqlCommand command)
    {
        command.Parameters.AddWithValue("m", _monitor);
        command.Parameters.AddWithValue("a", _a);
    }

    private static IEnumerable<string> Nodes(JsonElement plan)
    {
        yield return plan.GetProperty("Node Type").GetString() + (plan.TryGetProperty("Index Name", out var index) ? $" {index.GetString()}" : string.Empty);
        if (plan.TryGetProperty("Plans", out var children))
        {
            foreach (var node in children.EnumerateArray().SelectMany(Nodes))
            {
                yield return node;
            }
        }
    }

    [Fact]
    public async Task The_latest_results_of_a_monitor_keep_their_index_plan()
    {
        var (owner, app) = await CompareAsync(
            "latest 50 results of a monitor",
            "SELECT * FROM check_results WHERE monitor_id = @m AND organization_id = @a ORDER BY checked_at DESC LIMIT 50",
            "SELECT * FROM check_results WHERE monitor_id = @m ORDER BY checked_at DESC LIMIT 50");

        Assert.Contains("Index", app.Nodes, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", app.Nodes, StringComparison.Ordinal);
        Assert.True(app.Cost <= owner.Cost * 1.5 + 1, $"owner {owner.Cost}, app {app.Cost}");
    }

    [Fact]
    public async Task Counting_the_results_of_a_tenant_costs_about_the_same_as_with_the_tenant_by_hand()
    {
        var (owner, app) = await CompareAsync(
            "results of a tenant in the last day",
            "SELECT count(*) FROM check_results WHERE organization_id = @a AND checked_at > now() - interval '1 day'",
            "SELECT count(*) FROM check_results WHERE checked_at > now() - interval '1 day'");

        Assert.DoesNotContain("Seq Scan", app.Nodes, StringComparison.Ordinal);
        Assert.True(app.Cost <= owner.Cost * 1.5 + 1, $"owner {owner.Cost}, app {app.Cost}");
    }

    [Fact]
    public async Task Listing_the_monitors_of_a_tenant_stays_cheap()
    {
        var (owner, app) = await CompareAsync(
            "monitors of a tenant",
            "SELECT * FROM monitors WHERE organization_id = @a ORDER BY name",
            "SELECT * FROM monitors ORDER BY name");

        Assert.True(app.Cost <= owner.Cost * 1.5 + 1, $"owner {owner.Cost}, app {app.Cost}");
    }

    private sealed record QueryPlan(double Cost, double Milliseconds, string Nodes);
}
