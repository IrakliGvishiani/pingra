using System.ComponentModel.DataAnnotations;

namespace Pingra.Worker.Alerts;

/// <summary>How the worker sends alerts, bound from "Alerts" like the options about sending.</summary>
public sealed class AlertDispatcherOptions
{
    public const string SectionName = "Alerts";

    /// <summary>How long the dispatcher waits when nothing (more) is due.</summary>
    [Range(typeof(TimeSpan), "00:00:00.010", "00:01:00")]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Messages that are sent at the same time by this process.</summary>
    [Range(1, 100)]
    public int MaxConcurrency { get; set; } = 10;

    /// <summary>For one attempt, whatever the sender does. The lease is longer.</summary>
    [Range(typeof(TimeSpan), "00:00:00.200", "00:05:00")]
    public TimeSpan SendTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>On top of SendTimeout, for reading, writing and waiting for locks.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan LeaseMargin { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long running attempts may finish on shutdown. Has to be shorter than Worker:ShutdownTimeout.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:04:30")]
    public TimeSpan ShutdownGracePeriod { get; set; } = TimeSpan.FromSeconds(20);
}
