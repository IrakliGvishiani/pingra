using System.Diagnostics.Metrics;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Worker;

/// <summary>The last reading of <see cref="GaugeRun"/>. Null until the first one.</summary>
public sealed class WorkerGauges
{
    private OperationalReading? _last;

    public OperationalReading? Last
    {
        get => Volatile.Read(ref _last);
        set => Volatile.Write(ref _last, value);
    }
}

/// <summary>
/// Reads the numbers behind the gauges ("Worker:Gauges", every 15 seconds); a scrape never waits for the database. It takes the
/// metrics so that resolving it creates the gauges.
/// </summary>
public sealed class GaugeRun(IServiceScopeFactory scopes, WorkerGauges gauges, OperationalMetrics metrics)
{
    public OperationalMetrics Metrics => metrics;

    public async Task ExecuteAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        gauges.Last = await scope.ServiceProvider.GetRequiredService<OperationalReadings>().ReadAsync(ct);
    }
}

/// <summary>
/// Meter "Pingra.Operations": the outbox (deliveries that wait, the age of the oldest) and the rollup lag (now minus the
/// watermark). Ages are computed when they are observed, so they keep growing between two readings.
/// </summary>
public sealed class OperationalMetrics
{
    public const string MeterName = "Pingra.Operations";

    public OperationalMetrics(IMeterFactory meters, WorkerGauges gauges, TimeProvider time)
    {
        var meter = meters.Create(MeterName);
        meter.CreateObservableGauge(
            "pingra.outbox.depth",
            () => gauges.Last is { } last ? [new Measurement<long>(last.OutboxDepth)] : Array.Empty<Measurement<long>>(),
            description: "Alert deliveries that wait to be sent or retried.");
        meter.CreateObservableGauge(
            "pingra.outbox.oldest_age",
            () => gauges.Last?.OldestWaiting is { } oldest ? [new Measurement<double>((time.GetUtcNow() - oldest).TotalSeconds)] : Array.Empty<Measurement<double>>(),
            unit: "s",
            description: "Age of the oldest delivery that waits.");
        meter.CreateObservableGauge(
            "pingra.rollups.lag",
            () => gauges.Last?.RollupWatermark is { } watermark ? [new Measurement<double>((time.GetUtcNow() - watermark).TotalSeconds)] : Array.Empty<Measurement<double>>(),
            unit: "s",
            description: "Now minus the rollup watermark: how far the rollups are behind.");
    }
}
