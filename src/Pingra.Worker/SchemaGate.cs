using Pingra.Infrastructure.Persistence;

namespace Pingra.Worker;

/// <summary>Closed until the database has the schema this worker needs. Every loop waits for it before it starts.</summary>
public sealed class SchemaGate
{
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Open() => _open.TrySetResult();

    public Task WaitAsync(CancellationToken ct) => _open.Task.WaitAsync(ct);
}

/// <summary>
/// Opens the gate. The Worker never applies migrations, the API or the deployment does. Until then it looks every two
/// seconds and says so once in thirty.
/// </summary>
public sealed partial class SchemaGateService(
    SchemaGate gate, IServiceScopeFactory scopes, WorkerIdentity worker, TimeProvider time, ILogger<SchemaGateService> logger)
    : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset? warned = null;
        try
        {
            while (await FindObstacleAsync(stoppingToken) is { } obstacle)
            {
                var now = time.GetUtcNow();
                if (warned is null || now - warned >= WarningInterval)
                {
                    LogWaiting(logger, worker.Id, obstacle);
                    warned = now;
                }

                await Task.Delay(PollInterval, time, stoppingToken);
            }

            LogReady(logger, worker.Id);
            gate.Open();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopped before the database was ready.
        }
    }

    /// <summary>Null when there is none.</summary>
    private async Task<string?> FindObstacleAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ISchemaCheck>().IsUpToDateAsync(ct) ? null : "migrations are missing";
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return $"the database cannot be read ({e.GetType().Name})";
        }
    }

    [LoggerMessage(EventId = 1300, Level = LogLevel.Warning, Message = "Worker {WorkerId} waits for the database: {Obstacle}")]
    private static partial void LogWaiting(ILogger logger, string workerId, string obstacle);

    [LoggerMessage(EventId = 1301, Level = LogLevel.Information, Message = "The database is ready for worker {WorkerId}")]
    private static partial void LogReady(ILogger logger, string workerId);
}
