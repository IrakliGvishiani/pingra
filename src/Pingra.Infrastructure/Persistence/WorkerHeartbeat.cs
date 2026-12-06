namespace Pingra.Infrastructure.Persistence;

/// <summary>When a worker process last showed that it is alive (C1). Not data of a tenant.</summary>
public sealed class WorkerHeartbeat
{
    public string WorkerId { get; set; } = string.Empty;

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset SeenAt { get; set; }
}
