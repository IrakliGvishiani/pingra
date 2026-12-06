using Microsoft.EntityFrameworkCore;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Health;

/// <summary>The heartbeats of the worker processes (C1). One row per process; rows of processes gone for a day are removed.</summary>
public sealed class WorkerHeartbeats(PingraDbContext db)
{
    private static readonly TimeSpan _keep = TimeSpan.FromDays(1);

    public async Task BeatAsync(string workerId, DateTimeOffset startedAt, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.WorkerHeartbeats.FindAsync([workerId], ct);
        if (row is null)
        {
            db.WorkerHeartbeats.Add(new WorkerHeartbeat { WorkerId = workerId, StartedAt = startedAt, SeenAt = now });
        }
        else
        {
            row.SeenAt = now;
        }

        await db.SaveChangesAsync(ct);
        await db.WorkerHeartbeats.Where(h => h.SeenAt < now - _keep).ExecuteDeleteAsync(ct);
    }

    public Task<DateTimeOffset?> NewestAsync(CancellationToken ct) =>
        db.WorkerHeartbeats.MaxAsync(h => (DateTimeOffset?)h.SeenAt, ct);
}
