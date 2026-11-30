using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Worker;

namespace Pingra.Integration.Tests.Worker;

[Collection(PostgresCollection.Name)]
public sealed class SchemaGateTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WorkerNode NewNode(string database, TimeProvider? time = null) =>
        new(database, time ?? TimeProvider.System, new ScriptedExecutor(), openGate: false);

    private static List<string> Messages(WorkerNode node) => [.. node.Logs.GetSnapshot().Select(l => l.Message)];

    private static int Warnings(WorkerNode node) =>
        node.Logs.GetSnapshot().Count(l => l.Level == LogLevel.Warning && l.Message.Contains("waits for the database", StringComparison.Ordinal));

    private static async Task WaitAsync(Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), "The condition was not met in time.");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task Waits_for_the_migrations_starts_then_and_never_applies_them()
    {
        var database = await postgres.CreateDatabaseAsync(Ct);
        await using var node = NewNode(database);
        foreach (var service in node.Services.GetServices<IHostedService>())
        {
            await service.StartAsync(Ct);
        }

        await WaitAsync(() => Warnings(node) == 1);
        await Task.Delay(2_500, Ct); // looks again, and stays silent
        Assert.Equal(1, Warnings(node));
        Assert.Contains($"Worker {node.Id} waits for the database: migrations are missing", Messages(node));
        Assert.DoesNotContain(Messages(node), m => m.Contains("started", StringComparison.Ordinal) || m.Contains("claim", StringComparison.Ordinal));

        // Somebody else migrates.
        await using (var api = NewNode(database))
        {
            await api.Services.MigratePingraDatabaseAsync(Ct);
        }

        await WaitAsync(() => Messages(node).Contains($"CheckRunner started on worker {node.Id}"));
        await WaitAsync(() => Messages(node).Any(m => m.StartsWith("Maintenance started", StringComparison.Ordinal)));
        foreach (var service in node.Services.GetServices<IHostedService>())
        {
            await service.StopAsync(Ct);
        }

        Assert.DoesNotContain(node.Logs.GetSnapshot(), l => l.Level == LogLevel.Error);
    }

    [Fact]
    public async Task A_migrated_database_opens_the_gate_without_a_warning()
    {
        var database = await postgres.CreateDatabaseAsync(Ct);
        await using var node = NewNode(database);
        await node.Services.MigratePingraDatabaseAsync(Ct);
        await node.GateKeeper.StartAsync(Ct);
        await node.Services.GetRequiredService<SchemaGate>().WaitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(8), Ct);
        Assert.Equal(0, Warnings(node));
    }

    [Fact]
    public async Task Warns_once_in_thirty_seconds()
    {
        var time = new FakeTimeProvider();
        await using var node = NewNode("Host=127.0.0.1;Port=1;Timeout=1", time);
        await node.GateKeeper.StartAsync(Ct);
        await WaitAsync(() => Warnings(node) == 1);

        // 40 s in steps of the poll interval, so 20 looks: one more warning at 30 s.
        for (var second = 2; second <= 40; second += 2)
        {
            await Task.Delay(60, Ct); // lets the loop reach its next wait
            time.Advance(SchemaGateService.PollInterval);
        }

        await Task.Delay(200, Ct);
        Assert.InRange(Warnings(node), 1, 2);
        for (var i = 0; i < 20 && Warnings(node) < 2; i++)
        {
            time.Advance(SchemaGateService.PollInterval);
            await Task.Delay(100, Ct);
        }

        Assert.Equal(2, Warnings(node));
        Assert.DoesNotContain(node.Logs.GetSnapshot(), l => l.Level == LogLevel.Error);
        Assert.Contains(Messages(node), m => m.Contains("cannot be read", StringComparison.Ordinal));
        await node.GateKeeper.StopAsync(Ct);
    }

    [Fact]
    public async Task Stopping_while_waiting_is_clean()
    {
        await using var node = NewNode("Host=127.0.0.1;Port=1;Timeout=1");
        foreach (var service in node.Services.GetServices<IHostedService>())
        {
            await service.StartAsync(Ct);
        }

        await WaitAsync(() => Warnings(node) == 1);
        foreach (var service in node.Services.GetServices<IHostedService>())
        {
            await service.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.True(((BackgroundService)service).ExecuteTask!.IsCompletedSuccessfully);
        }
    }
}
