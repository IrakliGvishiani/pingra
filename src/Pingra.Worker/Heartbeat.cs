using Pingra.Infrastructure.Health;

namespace Pingra.Worker;

/// <summary>Writes the heartbeat of this worker, then remembers that it got through.</summary>
public sealed class HeartbeatRun(IServiceScopeFactory scopes, OwnHeartbeat own, WorkerIdentity worker, TimeProvider time)
{
    private readonly DateTimeOffset _startedAt = time.GetUtcNow();

    public async Task ExecuteAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WorkerHeartbeats>().BeatAsync(worker.Id, _startedAt, now, ct);
        own.Beat(now);
    }
}
