using System.ComponentModel.DataAnnotations;

namespace Pingra.Worker.Analytics;

/// <summary>Bound from "Rollups".</summary>
public sealed class RollupOptions
{
    public const string SectionName = "Rollups";

    /// <summary>How long a result may take to be written after its time.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:30:00")]
    public TimeSpan Settle { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How far back every run computes again, for results that arrive late. At least Settle.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "1.00:00:00")]
    public TimeSpan Trailing { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Hours of raw results in one transaction for each organization.</summary>
    [Range(1, 168)]
    public int HoursPerBatch { get; set; } = 6;

    /// <summary>Batches in one run, so that a backlog is worked off in pieces.</summary>
    [Range(1, 10_000)]
    public int MaxBatchesPerRun { get; set; } = 100;

    /// <summary>How long a worker holds the job without renewing. Renewed after every batch.</summary>
    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>Bound from "Retention" (docs/retention.md).</summary>
public sealed class RetentionOptions
{
    public const string SectionName = "Retention";

    /// <summary>Count instead of delete.</summary>
    public bool DryRun { get; set; }

    [Range(1, 100_000)]
    public int BatchSize { get; set; } = 5000;

    [Range(typeof(TimeSpan), "00:00:00", "00:01:00")]
    public TimeSpan PauseBetweenBatches { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>For each kind of row and organization in one run. The rest follows in the next run.</summary>
    [Range(1, 100_000)]
    public int MaxBatchesPerTarget { get; set; } = 100;

    [Range(2, 3650)]
    public int HourlyRollupDays { get; set; } = 90;

    [Range(90, 3650)]
    public int DailyRollupDays { get; set; } = 400;

    /// <summary>Messages that were sent or are dead.</summary>
    [Range(1, 3650)]
    public int DeliveryDays { get; set; } = 30;

    [Range(1, 3650)]
    public int TestDeliveryDays { get; set; } = 7;

    /// <summary>After they were resolved. At least the 90 days of the status history.</summary>
    [Range(90, 3650)]
    public int ResolvedIncidentDays { get; set; } = 400;

    /// <summary>After a refresh or one-time token expired.</summary>
    [Range(0, 365)]
    public int ExpiredTokenDays { get; set; } = 1;

    [Range(1, 3650)]
    public int UnconfirmedAccountDays { get; set; } = 14;

    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(10);
}
