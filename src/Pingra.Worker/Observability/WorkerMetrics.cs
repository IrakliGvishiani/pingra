using System.Collections.Frozen;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;

namespace Pingra.Worker.Observability;

/// <summary>Lower snake case names of enum values, computed once: the values of metric tags.</summary>
internal static class TagValues<TEnum>
    where TEnum : struct, Enum
{
    private static readonly FrozenDictionary<TEnum, string> _names =
        Enum.GetValues<TEnum>().ToFrozenDictionary(v => v, v => JsonNamingPolicy.SnakeCaseLower.ConvertName(v.ToString()));

    public static string Of(TEnum value) => _names[value];
}

/// <summary>Meter "Pingra.Checks": checks by outcome, their duration, and how late they started after they were due.</summary>
public sealed class CheckMetrics
{
    public const string MeterName = "Pingra.Checks";

    private readonly Counter<long> _completed;
    private readonly Histogram<double> _duration;
    private readonly Histogram<double> _startDelay;

    public CheckMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _completed = meter.CreateCounter<long>("pingra.checks.completed", description: "Checks that ended, by outcome (up or the type of the failure).");
        _duration = meter.CreateHistogram("pingra.checks.duration", "s", "How long a check took, by outcome.", tags: null, Buckets(0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60));
        _startDelay = meter.CreateHistogram(
            "pingra.checks.start_delay", "s", "How long after it was due a check started: claim lag and queueing.", tags: null, Buckets(0.1, 0.5, 1, 2, 5, 10, 30, 60, 300));
    }

    /// <summary>In seconds: the default buckets of OpenTelemetry are for milliseconds.</summary>
    private static InstrumentAdvice<double> Buckets(params double[] boundaries) => new() { HistogramBucketBoundaries = boundaries };

    public void Started(TimeSpan delay) => _startDelay.Record(Math.Max(0, delay.TotalSeconds));

    public void Completed(CheckOutcome outcome, TimeSpan duration)
    {
        var tag = new KeyValuePair<string, object?>("outcome", outcome.Failure is { } failure ? TagValues<CheckErrorType>.Of(failure.Type) : "up");
        _completed.Add(1, tag);
        _duration.Record(duration.TotalSeconds, tag);
    }
}

/// <summary>Meter "Pingra.Alerts": the end of every delivery attempt, by result and reason.</summary>
public sealed class DeliveryMetrics(IMeterFactory meters)
{
    public const string MeterName = "Pingra.Alerts";

    private readonly Counter<long> _deliveries = meters.Create(MeterName).CreateCounter<long>(
        "pingra.alerts.deliveries", description: "Delivery attempts, by result (sent, will_retry, dead, gone, lease_lost) and reason of a failure.");

    public void Ended(DeliveryCompletion completion, string? reason) => _deliveries.Add(
        1,
        new KeyValuePair<string, object?>("result", TagValues<DeliveryCompletion>.Of(completion)),
        new KeyValuePair<string, object?>("reason", reason ?? "none"));
}

/// <summary>Meter "Pingra.Retention": rows deleted, by kind. A dry run deletes nothing and counts nothing.</summary>
public sealed class RetentionMetrics(IMeterFactory meters)
{
    public const string MeterName = "Pingra.Retention";

    private readonly Counter<long> _deleted = meters.Create(MeterName).CreateCounter<long>(
        "pingra.retention.deleted_rows", description: "Rows deleted by the retention, by kind.");

    public void Deleted(string kind, int rows) => _deleted.Add(rows, new KeyValuePair<string, object?>("kind", kind));
}
