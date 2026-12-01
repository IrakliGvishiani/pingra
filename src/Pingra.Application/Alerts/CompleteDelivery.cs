using Pingra.Application.Common;
using Pingra.Domain.Alerts;

namespace Pingra.Application.Alerts;

/// <summary>Writes the end of an attempt. The row lock makes the decision (does this worker still hold it) final.</summary>
public sealed class CompleteDelivery(
    IUnitOfWork unitOfWork, IDeliveryLock deliveryLock, IDeliveries deliveries, RetrySchedule schedule, TimeProvider timeProvider)
{
    public Task<DeliveryCompletion> ExecuteAsync(ClaimedDelivery claimed, string workerId, SendResult result, CancellationToken ct) =>
        unitOfWork.InTransactionAsync(
            async () =>
            {
                var delivery = await deliveryLock.LockAsync(claimed.Id, ct) ? await deliveries.FindAsync(claimed.Id, ct) : null;
                return delivery is null
                    ? DeliveryCompletion.Gone
                    : delivery.Complete(workerId, claimed.LeaseUntil, result, schedule, timeProvider.GetUtcNow());
            },
            ct);
}
