using Microsoft.Extensions.Options;
using Pingra.Application.Alerts;
using Pingra.Application.Common;
using Pingra.Domain.Alerts;
using Pingra.Infrastructure.Hosting;
using Pingra.Worker.Observability;

namespace Pingra.Worker.Alerts;

/// <summary>
/// One claimed delivery in a scope of its own. Enters the tenant of the delivery without a user, so that everything it
/// reads and writes is limited to that organization by the same filters as a request.
/// </summary>
public sealed partial class DeliveryJob(
    ICurrentTenant tenant,
    SendAlert send,
    CompleteDelivery complete,
    DeliveryMetrics metrics,
    WorkerIdentity worker,
    IOptions<AlertDispatcherOptions> options,
    TimeProvider time,
    ILogger<DeliveryJob> logger)
{
    private static readonly TimeSpan _completionTimeout = TimeSpan.FromSeconds(5);

    public async Task ExecuteAsync(ClaimedDelivery claimed, CancellationToken ct)
    {
        using var activity = PingraActivity.Source.StartActivity("delivery");
        activity?.SetTag("pingra.delivery_id", claimed.Id);
        tenant.EnterAsSystem(claimed.OrganizationId);
        if (await SendAsync(claimed, ct) is not { } result)
        {
            metrics.Ended(DeliveryCompletion.Gone, null);
            LogDiscarded(logger, claimed.Id, worker.Id, DeliveryCompletion.Gone);
            return;
        }

        // Not the token of the shutdown: what was sent should be recorded, or it is sent again.
        using var timeout = new CancellationTokenSource(_completionTimeout, time);
        var completion = await complete.ExecuteAsync(claimed, worker.Id, result, timeout.Token);
        metrics.Ended(completion, result.Reason);
        if (completion is DeliveryCompletion.Gone or DeliveryCompletion.LeaseLost)
        {
            LogDiscarded(logger, claimed.Id, worker.Id, completion);
        }
        else
        {
            LogCompleted(logger, claimed.Id, worker.Id, completion, result.Reason);
        }
    }

    /// <summary>Null when there was nothing to send.</summary>
    private async Task<SendResult?> SendAsync(ClaimedDelivery claimed, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource(options.Value.SendTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        try
        {
            return await send.ExecuteAsync(claimed, worker.Id, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return SendResult.Failed(SendReasons.Timeout);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A fault of ours is a failed attempt, so that it ends. The type only: messages can contain targets and SQL.
            LogInternalError(logger, claimed.Id, worker.Id, e.GetType().Name);
            return SendResult.Failed(SendReasons.InternalError);
        }
    }

    [LoggerMessage(EventId = 1410, Level = LogLevel.Error, Message = "Internal error in delivery {DeliveryId} on worker {WorkerId} ({ExceptionType})")]
    private static partial void LogInternalError(ILogger logger, Guid deliveryId, string workerId, string exceptionType);

    [LoggerMessage(EventId = 1411, Level = LogLevel.Information, Message = "Delivery {DeliveryId} on worker {WorkerId}: {Completion} {Reason}")]
    private static partial void LogCompleted(ILogger logger, Guid deliveryId, string workerId, DeliveryCompletion completion, string? reason);

    [LoggerMessage(EventId = 1412, Level = LogLevel.Information, Message = "The attempt of delivery {DeliveryId} on worker {WorkerId} was discarded: {Completion}")]
    private static partial void LogDiscarded(ILogger logger, Guid deliveryId, string workerId, DeliveryCompletion completion);
}
