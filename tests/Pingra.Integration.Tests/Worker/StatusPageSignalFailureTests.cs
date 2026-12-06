using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pingra.Domain.Checks;
using Pingra.Infrastructure.Redis;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.RateLimiting;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Pingra.Integration.Tests.Worker;

/// <summary>
/// Redis only carries the signal to status pages (ADR 0016). When it cannot be reached, or when it answers with an error, the
/// Worker still opens and closes incidents and commits them; only the version bump is skipped, with a warning and a counter.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StatusPageSignalFailureTests(PostgresFixture postgres) : CheckEngineTest(postgres)
{
    private const string Prefix = "test:";

    [Fact]
    public async Task Without_redis_incidents_still_open_and_close_and_only_the_signal_is_skipped()
    {
        await using var unreachable = await ConnectionMultiplexer.ConnectAsync("127.0.0.1:1,abortConnect=false,connectTimeout=200,connectRetry=0");

        await RunIncidentAsync(unreachable, "unreachable");
    }

    [Fact]
    public async Task When_redis_answers_with_an_error_incidents_still_open_and_close_and_only_the_signal_is_skipped()
    {
        await using var container = new RedisBuilder(ApiFixture.RedisImage).Build();
        await container.StartAsync(Ct);
        await using var redis = await ConnectionMultiplexer.ConnectAsync(container.GetConnectionString());

        // INCR on a value that is not a number fails in Redis: a real error answer, not a lost connection.
        await redis.GetDatabase().StringSetAsync($"{Prefix}status:org:{OrganizationId:N}", "not a number");

        await RunIncidentAsync(redis, "error");
    }

    private async Task RunIncidentAsync(IConnectionMultiplexer redis, string reason)
    {
        var node = NewNode(configure: services =>
        {
            services.AddMetrics();
            services.AddSingleton(redis);
            services.AddOptions<RedisOptions>().Configure(o => (o.ConnectionString, o.KeyPrefix) = ("unused", Prefix));
            services.AddPingraStatusPageSignals();
        });
        using var log = new MeasurementLog(node.Services.GetRequiredService<IMeterFactory>());
        var id = await NewMonitorAsync(failures: 1);

        async Task<CompletionStatus> CheckAsync(CheckOutcome outcome)
        {
            Assert.Single(await ClaimAsync(node));
            var completion = await CompleteAsync(node, id, outcome);
            Time.Offset += TimeSpan.FromHours(1);
            return completion.Status;
        }

        Assert.Equal(CompletionStatus.Recorded, await CheckAsync(Failure));
        Assert.Equal(1, await CountAsync("incidents WHERE status = 'Open'")); // committed: read on another connection

        Assert.Equal(CompletionStatus.Recorded, await CheckAsync(Success));
        Assert.Equal(CompletionStatus.Recorded, await CheckAsync(Success)); // two successes recover
        Assert.Equal(0, await CountAsync("incidents WHERE status = 'Open'"));
        Assert.Equal(1, await CountAsync("incidents WHERE status = 'Resolved'"));
        Assert.Equal(3, await CountAsync("check_results"));

        Assert.Equal(2, log.Sum("pingra.status_pages.signal_failures", $"reason={reason}"));
        Assert.Contains(
            node.Logs.GetSnapshot(),
            r => r.Level == LogLevel.Warning && r.Category == typeof(RedisStatusPageVersions).FullName);
    }
}
