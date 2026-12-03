using Microsoft.Extensions.Options;

namespace Pingra.Worker.Loops;

/// <summary>
/// Base for a loop that works at a fixed interval: it logs a heartbeat, then does <see cref="RunIterationAsync"/>. A
/// failed iteration is logged and the next one follows at the next tick. Loops that claim work use <see cref="ClaimLoop{T}"/>.
/// Shutdown is graceful: the stopping token ends the wait and the loop exits after the current iteration.
/// </summary>
public abstract partial class HeartbeatLoopService(
    IOptionsMonitor<LoopOptions> options,
    SchemaGate gate,
    WorkerIdentity identity,
    TimeProvider timeProvider,
    ILogger logger) : BackgroundService
{
    /// <summary>Name of the loop; also the name of its options ("Worker:{LoopName}").</summary>
    public abstract string LoopName { get; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Get(LoopName).HeartbeatInterval;
        try
        {
            await gate.WaitAsync(stoppingToken);
            using var timer = new PeriodicTimer(interval, timeProvider);
            LogStarted(logger, LoopName, identity.Id, interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                LogHeartbeat(logger, LoopName, identity.Id);
                try
                {
                    await RunIterationAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // The type only: messages can contain SQL and values.
                    LogFailed(logger, LoopName, identity.Id, e.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }

        LogStopped(logger, LoopName, identity.Id);
    }

    /// <summary>One iteration of the loop.</summary>
    protected abstract Task RunIterationAsync(CancellationToken cancellationToken);

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "{Loop} started on worker {WorkerId}, heartbeat every {Interval}")]
    private static partial void LogStarted(ILogger logger, string loop, string workerId, TimeSpan interval);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information, Message = "{Loop} heartbeat from worker {WorkerId}")]
    private static partial void LogHeartbeat(ILogger logger, string loop, string workerId);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Error, Message = "{Loop} failed on worker {WorkerId} ({ExceptionType})")]
    private static partial void LogFailed(ILogger logger, string loop, string workerId, string exceptionType);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "{Loop} stopped on worker {WorkerId}")]
    private static partial void LogStopped(ILogger logger, string loop, string workerId);
}
