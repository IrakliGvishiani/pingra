using Microsoft.Extensions.Options;
using Pingra.Application.Checks;
using Pingra.Domain.Checks;
using Pingra.Worker.Loops;

namespace Pingra.Worker.Checks;

/// <summary>
/// Claims due monitors and checks them. A monitor that was due many times runs once.
/// </summary>
public sealed partial class CheckRunnerService(
    IServiceScopeFactory scopes,
    IOptions<CheckRunnerOptions> options,
    SchemaGate gate,
    WorkerIdentity worker,
    TimeProvider time,
    ILogger<CheckRunnerService> logger) : BackgroundService
{
    private static readonly TimeSpan _releaseTimeout = TimeSpan.FromSeconds(5);

    private readonly CheckRunnerOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await gate.WaitAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return; // Stopped before the database was ready.
        }

        LogStarted(logger, worker.Id);
        var loop = new ClaimLoop<ClaimedMonitor>(
            _options.MaxConcurrency, _options.PollInterval, _options.ShutdownGracePeriod, time, ClaimAsync, RunAsync);
        await loop.RunAsync(stoppingToken);
        await ReleaseAsync();
        LogStopped(logger, worker.Id);
    }

    private async Task<IReadOnlyList<ClaimedMonitor>> ClaimAsync(int limit, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IMonitorLeases>().ClaimAsync(worker.Id, limit, time.GetUtcNow(), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogClaimFailed(logger, worker.Id, e.GetType().Name);
            return [];
        }
    }

    /// <summary>Never throws. When reading or completing fails (the database is gone), the lease stays, so it is tried
    /// again when that ends, and not in a tight loop.</summary>
    private async Task RunAsync(ClaimedMonitor monitor, CancellationToken abort)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var completion = await scope.ServiceProvider.GetRequiredService<MonitorCheckJob>().ExecuteAsync(monitor, abort);
            if (completion.Status is not CompletionStatus.Recorded)
            {
                LogDiscarded(logger, monitor.Id, worker.Id, completion.Status);
            }
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            // Shutdown. The lease is released.
        }
        catch (Exception e)
        {
            // The type only: messages can contain parts of URLs and SQL.
            LogCheckFailed(logger, monitor.Id, worker.Id, e.GetType().Name);
        }
    }

    private async Task ReleaseAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(_releaseTimeout);
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IMonitorLeases>().ReleaseAllAsync(worker.Id, timeout.Token);
        }
        catch (Exception e)
        {
            LogReleaseFailed(logger, worker.Id, e.GetType().Name); // they end on their own
        }
    }

    [LoggerMessage(EventId = 1200, Level = LogLevel.Information, Message = "CheckRunner started on worker {WorkerId}")]
    private static partial void LogStarted(ILogger logger, string workerId);

    [LoggerMessage(EventId = 1201, Level = LogLevel.Information, Message = "CheckRunner stopped on worker {WorkerId}")]
    private static partial void LogStopped(ILogger logger, string workerId);

    [LoggerMessage(EventId = 1202, Level = LogLevel.Error, Message = "Worker {WorkerId} could not claim monitors ({ExceptionType})")]
    private static partial void LogClaimFailed(ILogger logger, string workerId, string exceptionType);

    [LoggerMessage(EventId = 1203, Level = LogLevel.Error, Message = "The check of monitor {MonitorId} on worker {WorkerId} broke ({ExceptionType})")]
    private static partial void LogCheckFailed(ILogger logger, Guid monitorId, string workerId, string exceptionType);

    [LoggerMessage(EventId = 1204, Level = LogLevel.Information, Message = "The result of monitor {MonitorId} on worker {WorkerId} was discarded: {Status}")]
    private static partial void LogDiscarded(ILogger logger, Guid monitorId, string workerId, CompletionStatus status);

    [LoggerMessage(EventId = 1205, Level = LogLevel.Warning, Message = "Worker {WorkerId} could not release its leases ({ExceptionType})")]
    private static partial void LogReleaseFailed(ILogger logger, string workerId, string exceptionType);
}
