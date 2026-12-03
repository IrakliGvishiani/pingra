namespace Pingra.Infrastructure.Persistence;

/// <summary>A job that only one worker runs at a time, and how far it got. Not data of a tenant.</summary>
public sealed class WorkerJob
{
    public string Name { get; set; } = string.Empty;

    public string? LeaseOwner { get; set; }

    public DateTimeOffset? LeaseUntil { get; set; }

    /// <summary>Everything before it is done. For rollups: raw results before it are rolled up.</summary>
    public DateTimeOffset? Watermark { get; set; }
}
