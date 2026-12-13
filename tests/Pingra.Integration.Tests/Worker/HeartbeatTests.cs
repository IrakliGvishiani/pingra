using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Pingra.Infrastructure.Health;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Worker;
using Pingra.Worker.Loops;

namespace Pingra.Integration.Tests.Worker;

/// <summary>
/// Each worker writes a heartbeat (C1). The API reports its age as "worker" (degraded, not unhealthy: the API itself still
/// works); the Worker is only ready while its own heartbeat reaches the database.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class HeartbeatTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset _start = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(_start);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<WorkerNode> NodeAsync()
    {
        var database = await postgres.NewTestDatabaseAsync(Ct);
        var node = new WorkerNode(database, _time, new ScriptedExecutor());
        await node.Services.MigratePingraDatabaseAsync(Ct);
        return node;
    }

    private static async Task<HealthCheckResult> CheckAsync<T>(IServiceProvider services)
        where T : IHealthCheck
    {
        await using var scope = services.CreateAsyncScope();
        var check = ActivatorUtilities.CreateInstance<T>(scope.ServiceProvider);
        var registration = new HealthCheckRegistration("x", check, HealthStatus.Unhealthy, null);
        return await check.CheckHealthAsync(new HealthCheckContext { Registration = registration }, Ct);
    }

    private static async Task BeatAsync(IServiceProvider services, string worker, DateTimeOffset now)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WorkerHeartbeats>().BeatAsync(worker, _start, now, Ct);
    }

    [Fact]
    public async Task The_newest_heartbeat_of_any_worker_counts_and_long_gone_workers_are_removed()
    {
        await using var node = await NodeAsync();
        await using (var scope = node.Services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<WorkerHeartbeats>().NewestAsync(Ct));
        }

        await BeatAsync(node.Services, "w1", _start);
        await BeatAsync(node.Services, "w2", _start.AddSeconds(10));
        await BeatAsync(node.Services, "w1", _start.AddSeconds(5)); // an update, not a second row

        await using (var scope = node.Services.CreateAsyncScope())
        {
            Assert.Equal(_start.AddSeconds(10), await scope.ServiceProvider.GetRequiredService<WorkerHeartbeats>().NewestAsync(Ct));
            Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<PingraDbContext>().WorkerHeartbeats.CountAsync(Ct));
        }

        await BeatAsync(node.Services, "w1", _start.AddDays(1).AddSeconds(11)); // w2 was last seen more than a day before

        await using (var scope = node.Services.CreateAsyncScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<PingraDbContext>().WorkerHeartbeats.ToListAsync(Ct);
            Assert.Equal(["w1"], rows.Select(r => r.WorkerId));
            Assert.Equal(_start, rows[0].StartedAt);
        }
    }

    [Fact]
    public async Task The_api_reports_a_missing_or_old_heartbeat_as_degraded()
    {
        await using var node = await NodeAsync();

        var none = await CheckAsync<WorkerHeartbeatHealthCheck>(node.Services);
        Assert.Equal((HealthStatus.Degraded, "No worker has reported"), (none.Status, none.Description));

        await BeatAsync(node.Services, "w1", _start);
        _time.Advance(TimeSpan.FromSeconds(90)); // the default maximum age
        var fresh = await CheckAsync<WorkerHeartbeatHealthCheck>(node.Services);
        Assert.Equal(HealthStatus.Healthy, fresh.Status);
        Assert.Equal(90d, fresh.Data["ageSeconds"]);

        _time.Advance(TimeSpan.FromSeconds(1));
        var old = await CheckAsync<WorkerHeartbeatHealthCheck>(node.Services);
        Assert.Equal((HealthStatus.Degraded, "The newest worker heartbeat is too old"), (old.Status, old.Description));
        Assert.Equal(91d, old.Data["ageSeconds"]);
    }

    [Fact]
    public async Task A_worker_is_ready_only_while_its_own_heartbeat_reaches_the_database()
    {
        await using var node = await NodeAsync();
        Assert.Contains(node.Services.GetServices<IHostedService>(), s => s is HeartbeatService);

        var before = await CheckAsync<OwnHeartbeatHealthCheck>(node.Services);
        Assert.Equal((HealthStatus.Unhealthy, "No heartbeat yet"), (before.Status, before.Description));

        await node.Services.GetRequiredService<HeartbeatRun>().ExecuteAsync(Ct);
        await using (var scope = node.Services.CreateAsyncScope())
        {
            Assert.Equal(_start, await scope.ServiceProvider.GetRequiredService<WorkerHeartbeats>().NewestAsync(Ct));
        }

        _time.Advance(TimeSpan.FromSeconds(90));
        Assert.Equal(HealthStatus.Healthy, (await CheckAsync<OwnHeartbeatHealthCheck>(node.Services)).Status);

        _time.Advance(TimeSpan.FromSeconds(1));
        var stale = await CheckAsync<OwnHeartbeatHealthCheck>(node.Services);
        Assert.Equal((HealthStatus.Unhealthy, "The heartbeat is too old"), (stale.Status, stale.Description));
    }

    [Fact]
    public async Task A_heartbeat_that_was_not_written_does_not_count()
    {
        var database = await postgres.NewTestDatabaseAsync(Ct); // without the tables
        await using var node = new WorkerNode(database, _time, new ScriptedExecutor());

        await Assert.ThrowsAnyAsync<Exception>(() => node.Services.GetRequiredService<HeartbeatRun>().ExecuteAsync(Ct));

        var result = await CheckAsync<OwnHeartbeatHealthCheck>(node.Services);
        Assert.Equal((HealthStatus.Unhealthy, "No heartbeat yet"), (result.Status, result.Description));
    }
}
