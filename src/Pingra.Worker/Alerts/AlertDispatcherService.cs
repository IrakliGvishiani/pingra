using Microsoft.Extensions.Options;
using Pingra.Application.Alerts;
using Pingra.Worker.Loops;

namespace Pingra.Worker.Alerts;

/// <summary>
/// Claims due deliveries of the outbox and sends them. A delivery arrives at least once: when a worker dies after sending
/// and before recording it, the lease ends and another worker sends it again, with the same delivery id.
/// </summary>
public sealed partial class AlertDispatcherService(
    IServiceScopeFactory scopes,
    IOptions<AlertDispatcherOptions> options,
    SchemaGate gate,
    WorkerIdentity worker,
    TimeProvider time,
    ILogger<AlertDispatcherService> logger) : BackgroundService
{
    private static readonly TimeSpan _releaseTimeout = TimeSpan.FromSeconds(5);

    private readonly AlertDispatcherOptions _options = options.Value;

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
        var loop = new ClaimLoop<ClaimedDelivery>(
            _options.MaxConcurrency, _options.PollInterval, _options.ShutdownGracePeriod, time, ClaimAsync, RunAsync);
        await loop.RunAsync(stoppingToken);
        await ReleaseAsync();
        LogStopped(logger, worker.Id);
    }

    private async Task<IReadOnlyList<ClaimedDelivery>> ClaimAsync(int limit, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IDeliveryLeases>()
                .ClaimAsync(worker.Id, limit, time.GetUtcNow(), _options.SendTimeout + _options.LeaseMargin, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogClaimFailed(logger, worker.Id, e.GetType().Name);
            return [];
        }
    }

    /// <summary>Never throws. When completing fails (the database is gone), the lease stays, and it is sent again when that ends.</summary>
    private async Task RunAsync(ClaimedDelivery delivery, CancellationToken abort)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<DeliveryJob>().ExecuteAsync(delivery, abort);
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            // Shutdown. The lease is released.
        }
        catch (Exception e)
        {
            // The type only: messages can contain targets and SQL.
            LogDeliveryFailed(logger, delivery.Id, worker.Id, e.GetType().Name);
        }
    }

    private async Task ReleaseAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(_releaseTimeout);
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IDeliveryLeases>().ReleaseAllAsync(worker.Id, timeout.Token);
        }
        catch (Exception e)
        {
            LogReleaseFailed(logger, worker.Id, e.GetType().Name); // they end on their own
        }
    }

    [LoggerMessage(EventId = 1400, Level = LogLevel.Information, Message = "AlertDispatcher started on worker {WorkerId}")]
    private static partial void LogStarted(ILogger logger, string workerId);

    [LoggerMessage(EventId = 1401, Level = LogLevel.Information, Message = "AlertDispatcher stopped on worker {WorkerId}")]
    private static partial void LogStopped(ILogger logger, string workerId);

    [LoggerMessage(EventId = 1402, Level = LogLevel.Error, Message = "Worker {WorkerId} could not claim deliveries ({ExceptionType})")]
    private static partial void LogClaimFailed(ILogger logger, string workerId, string exceptionType);

    [LoggerMessage(EventId = 1403, Level = LogLevel.Error, Message = "Delivery {DeliveryId} on worker {WorkerId} broke ({ExceptionType})")]
    private static partial void LogDeliveryFailed(ILogger logger, Guid deliveryId, string workerId, string exceptionType);

    [LoggerMessage(EventId = 1404, Level = LogLevel.Warning, Message = "Worker {WorkerId} could not release its deliveries ({ExceptionType})")]
    private static partial void LogReleaseFailed(ILogger logger, string workerId, string exceptionType);
}
