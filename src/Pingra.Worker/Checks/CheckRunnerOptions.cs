using System.ComponentModel.DataAnnotations;

namespace Pingra.Worker.Checks;

/// <summary>How the worker runs checks, bound from "Checks" like the options about targets.</summary>
public sealed class CheckRunnerOptions
{
    public const string SectionName = "Checks";

    /// <summary>How long the runner waits when nothing (more) is due.</summary>
    [Range(typeof(TimeSpan), "00:00:00.010", "00:01:00")]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(1000);

    /// <summary>Checks that run at the same time in this process.</summary>
    [Range(1, 500)]
    public int MaxConcurrency { get; set; } = 10;

    /// <summary>How long running checks may finish on shutdown. Has to be shorter than Worker:ShutdownTimeout.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:04:30")]
    public TimeSpan ShutdownGracePeriod { get; set; } = TimeSpan.FromSeconds(20);
}
