using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Pingra.Worker;
using Pingra.Worker.Checks;
using Pingra.Worker.Loops;

namespace Pingra.Integration.Tests.Worker;

public sealed class WorkerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider BuildServices(FakeTimeProvider time, Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings ?? new Dictionary<string, string?>
            {
                ["Worker:AlertDispatcher:HeartbeatInterval"] = "00:00:10",
                ["Worker:Maintenance:HeartbeatInterval"] = "00:01:00",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddPingraWorker(configuration);
        services.AddSingleton<TimeProvider>(time);
        services.AddFakeLogging();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Registers_the_hosted_loops()
    {
        using var services = BuildServices(new FakeTimeProvider());

        var loops = services.GetServices<IHostedService>().Select(s => s.GetType()).ToList();

        Assert.Equal([typeof(SchemaGateService), typeof(CheckRunnerService), typeof(AlertDispatcherService), typeof(MaintenanceService)], loops);
    }

    [Fact]
    public async Task A_loop_logs_one_heartbeat_per_configured_interval_and_stops_gracefully()
    {
        var time = new FakeTimeProvider();
        await using var services = BuildServices(time);
        var collector = services.GetFakeLogCollector();
        var loop = services.GetServices<IHostedService>().OfType<AlertDispatcherService>().Single();
        int Heartbeats() => collector.GetSnapshot().Count(r => r.Message.StartsWith("AlertDispatcher heartbeat", StringComparison.Ordinal));

        await StartAndWaitAsync(services, loop, collector, "AlertDispatcher");
        Assert.Equal(0, Heartbeats());

        for (var expected = 1; expected <= 3; expected++)
        {
            time.Advance(TimeSpan.FromSeconds(10));
            await WaitUntilAsync(() => Heartbeats() == expected);
        }

        time.Advance(TimeSpan.FromSeconds(9));
        await Task.Delay(50, Ct);
        Assert.Equal(3, Heartbeats());

        await loop.StopAsync(Ct);
        Assert.NotNull(loop.ExecuteTask);
        Assert.True(loop.ExecuteTask.IsCompletedSuccessfully);
        Assert.Contains(collector.GetSnapshot(), r => r.Message.StartsWith("AlertDispatcher stopped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Heartbeats_include_the_worker_id()
    {
        var time = new FakeTimeProvider();
        await using var services = BuildServices(time);
        var identity = services.GetRequiredService<WorkerIdentity>();
        var collector = services.GetFakeLogCollector();
        var loop = services.GetServices<IHostedService>().OfType<MaintenanceService>().Single();

        await StartAndWaitAsync(services, loop, collector, "Maintenance");
        time.Advance(TimeSpan.FromMinutes(1));
        await WaitUntilAsync(() => collector.GetSnapshot().Any(r => r.Message.Contains("heartbeat", StringComparison.Ordinal)));
        await loop.StopAsync(Ct);

        Assert.Contains(collector.GetSnapshot(), r => r.Message == $"Maintenance heartbeat from worker {identity.Id}");
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:05")]
    [InlineData("02:00:00")]
    public void An_out_of_range_interval_fails_validation(string interval)
    {
        using var services = BuildServices(new FakeTimeProvider(), new Dictionary<string, string?>
        {
            ["Worker:Maintenance:HeartbeatInterval"] = interval,
        });

        var monitor = services.GetRequiredService<IOptionsMonitor<LoopOptions>>();
        Assert.Throws<OptionsValidationException>(() => monitor.Get(MaintenanceService.Name));
    }

    [Fact]
    public void Shutdown_timeout_is_applied_to_the_host()
    {
        using var services = BuildServices(new FakeTimeProvider(), new Dictionary<string, string?>
        {
            ["Worker:ShutdownTimeout"] = "00:00:12",
        });

        Assert.Equal(TimeSpan.FromSeconds(12), services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout);
    }

    [Fact]
    public void Worker_ids_are_unique_per_process_instance()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => WorkerIdentity.Create("host", 42).Id).ToHashSet();
        Assert.Equal(1000, ids.Count);
    }

    [Fact]
    public void Worker_id_is_safe_and_bounded()
    {
        var id = WorkerIdentity.Create("My Very Long Machine Name With Spaces And Symbols !@# 0123456789", 123456).Id;

        Assert.Matches("^[a-z0-9-]+$", id);
        Assert.True(id.Length <= 64, id);
        Assert.Contains("-123456-", id, StringComparison.Ordinal);
    }

    /// <summary>
    /// Since .NET 10, ExecuteAsync runs in the background after StartAsync returns. The loop logs
    /// "started" only after its timer exists, so the fake clock can be advanced safely afterwards.
    /// </summary>
    private static async Task StartAndWaitAsync(ServiceProvider services, IHostedService loop, FakeLogCollector collector, string loopName)
    {
        services.GetRequiredService<SchemaGate>().Open();
        await loop.StartAsync(Ct);
        await WaitUntilAsync(() => collector.GetSnapshot().Any(r => r.Message.StartsWith($"{loopName} started", StringComparison.Ordinal)));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("Condition was not met within 5 seconds.");
            }

            await Task.Delay(10, Ct);
        }
    }
}
