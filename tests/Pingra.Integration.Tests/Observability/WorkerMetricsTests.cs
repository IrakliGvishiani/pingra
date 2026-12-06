using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Checks;
using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;
using Pingra.Integration.Tests.Alerts;
using Pingra.Integration.Tests.Analytics;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.RateLimiting;
using Pingra.Integration.Tests.Worker;
using Pingra.Worker;
using Pingra.Worker.Checks;
using Pingra.Worker.Observability;

namespace Pingra.Integration.Tests.Observability;

/// <summary>Checks: how many by outcome, how long they took, how late they started after they were due (C2).</summary>
[Collection(PostgresCollection.Name)]
public sealed class CheckMetricsTests(PostgresFixture postgres) : CheckEngineTest(postgres)
{
    [Fact]
    public async Task Each_check_is_counted_and_timed_by_outcome_with_how_late_it_started()
    {
        Time.Freeze();
        var node = NewNode();
        using var log = new MeasurementLog(node.Services.GetRequiredService<IMeterFactory>());
        await NewMonitorAsync(ago: 4, path: "ok");
        await NewMonitorAsync(ago: 2, path: "bad");
        Executor.Answer = (request, _) => Task.FromResult(request.Url.Value.EndsWith("/bad", StringComparison.Ordinal)
            ? CheckExchange.Answered(new CheckObservation(503, 5, null))
            : ScriptedExecutor.Ok);

        foreach (var claimed in await ClaimAsync(node))
        {
            await using var scope = node.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<MonitorCheckJob>().ExecuteAsync(claimed, Ct);
        }

        Assert.Equal(1, log.Sum("pingra.checks.completed", "outcome=up"));
        Assert.Equal(1, log.Sum("pingra.checks.completed", "outcome=unexpected_status"));
        Assert.Single(log.Values("pingra.checks.duration", "outcome=up"));
        Assert.Single(log.Values("pingra.checks.duration", "outcome=unexpected_status"));
        Assert.Equal([4d, 2d], log.Values("pingra.checks.start_delay"));
    }

    /// <summary>The default buckets of OpenTelemetry are for milliseconds: in seconds, everything would land in the first one.</summary>
    [Fact]
    public void Durations_have_buckets_for_seconds()
    {
        using var factory = new TestMeterFactory();
        var histograms = new List<Histogram<double>>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, _) =>
        {
            if (ReferenceEquals(instrument.Meter.Scope, factory) && instrument is Histogram<double> histogram)
            {
                histograms.Add(histogram);
            }
        };
        listener.Start();

        _ = new CheckMetrics(factory);

        Assert.Equal(2, histograms.Count);
        Assert.All(histograms, h => Assert.True(
            h.Advice?.HistogramBucketBoundaries is { Count: >= 8 } b && b[0] <= 0.1 && b[^1] >= 60, $"{h.Name} has no buckets for seconds"));
    }
}

/// <summary>Deliveries: the end of every attempt, with the reason of a failure (C2).</summary>
[Collection(PostgresCollection.Name)]
public sealed class DeliveryMetricsTests(PostgresFixture postgres) : DeliveryTest(postgres)
{
    [Fact]
    public async Task Every_attempt_is_counted_by_result_and_reason()
    {
        Time.Freeze();
        await NewDeliveriesAsync(count: 2);
        var node = NewDispatcherNode();
        using var log = new MeasurementLog(node.Services.GetRequiredService<IMeterFactory>());
        var calls = 0;
        Sender.Answer = (_, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1 ? SendResult.Failed("status_503") : SendResult.Sent);

        Assert.Equal(2, await DispatchAsync(node));
        Time.Offset += TimeSpan.FromHours(1);
        Assert.Equal(1, await DispatchAsync(node));

        Assert.Equal(1, log.Sum("pingra.alerts.deliveries", "result=will_retry,reason=status_503"));
        Assert.Equal(2, log.Sum("pingra.alerts.deliveries", "result=sent,reason=none"));
    }
}

/// <summary>Values that a loop samples every few seconds: the outbox and how far the rollups lag behind (C2).</summary>
[Collection(PostgresCollection.Name)]
public sealed class OperationalGaugeTests(PostgresFixture postgres) : DeliveryTest(postgres)
{
    [Fact]
    public async Task The_outbox_and_the_rollup_lag_are_sampled()
    {
        Time.Freeze();
        var node = NewDispatcherNode();
        using var log = new MeasurementLog(node.Services.GetRequiredService<IMeterFactory>());

        await node.Services.GetRequiredService<GaugeRun>().ExecuteAsync(Ct);
        log.Observe();
        Assert.Equal(0, log.Sum("pingra.outbox.depth"));
        Assert.Empty(log.Values("pingra.outbox.oldest_age"));
        Assert.Empty(log.Values("pingra.rollups.lag")); // no watermark yet

        var deliveries = await NewDeliveriesAsync(count: 3);
        Time.Offset += TimeSpan.FromSeconds(90);
        await SqlAsync("UPDATE worker_jobs SET watermark = @t WHERE name = 'rollups'", ("t", Now.AddMinutes(-5)));
        await SqlAsync("UPDATE alert_deliveries SET status = 'Sent' WHERE id = @id", ("id", deliveries[0].Id)); // not waiting any more
        await SqlAsync("UPDATE alert_deliveries SET created_at = @t WHERE id = @id", ("t", Now), ("id", deliveries[1].Id)); // a newer one

        await node.Services.GetRequiredService<GaugeRun>().ExecuteAsync(Ct);
        using var after = new MeasurementLog(node.Services.GetRequiredService<IMeterFactory>());
        after.Observe();
        Assert.Equal(2, after.Sum("pingra.outbox.depth"));
        Assert.Equal([90d], after.Values("pingra.outbox.oldest_age"));
        Assert.Equal([300d], after.Values("pingra.rollups.lag"));
    }
}

/// <summary>Retention: the rows that were deleted, by kind; a dry run deletes nothing and counts nothing (C2).</summary>
[Collection(PostgresCollection.Name)]
public sealed class RetentionMetricsTests(PostgresFixture postgres) : AnalyticsTest(postgres)
{
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    public async Task Deleted_rows_are_counted_by_kind(bool dryRun, int counted)
    {
        await SqlAsync("UPDATE organizations SET plan_id = @p WHERE id = @o", ("p", Pingra.Domain.Organizations.Plan.FreeId), ("o", OrganizationId));
        var monitor = await NewMonitorAsync();
        await AddResultAsync(monitor, Now.AddDays(-10));
        await AddResultAsync(monitor, Now.AddDays(-10).AddMinutes(1));
        await SqlAsync("UPDATE worker_jobs SET watermark = @t WHERE name = 'rollups'", ("t", Now));
        var node = NewNode(With(("Retention:DryRun", dryRun ? "true" : "false")));
        using var log = new MeasurementLog(node.Services.GetRequiredService<IMeterFactory>());

        await node.Services.GetRequiredService<Pingra.Worker.Analytics.RetentionRun>().ExecuteAsync(Ct);

        Assert.Equal(counted, log.Sum("pingra.retention.deleted_rows", "kind=RawResults"));
    }
}
