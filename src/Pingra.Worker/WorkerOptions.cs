using System.ComponentModel.DataAnnotations;

namespace Pingra.Worker;

/// <summary>Host-wide worker settings, bound from the "Worker" section.</summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    /// <summary>How long the host waits for loops to finish their current iteration on shutdown.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Settings for one hosted loop, bound from "Worker:{LoopName}" as named options
/// (CheckRunner, AlertDispatcher, Maintenance).
/// </summary>
public sealed class LoopOptions
{
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(30);
}
