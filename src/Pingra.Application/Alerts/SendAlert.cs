using Pingra.Domain.Alerts;

namespace Pingra.Application.Alerts;

/// <summary>One attempt to send a claimed delivery. Changes nothing: what it means is decided by <see cref="CompleteDelivery"/>.</summary>
public sealed class SendAlert(IDeliveries deliveries, RecipientFinder recipients, AlertSenders senders, RetrySchedule schedule)
{
    /// <summary>Null when the delivery is gone or somebody else has it by now, so that nothing was sent.</summary>
    public async Task<SendResult?> ExecuteAsync(ClaimedDelivery claimed, string workerId, CancellationToken ct)
    {
        var delivery = await deliveries.ReadAsync(claimed.Id, ct);
        if (delivery is null || !delivery.IsHeldBy(workerId, claimed.LeaseUntil))
        {
            return null;
        }

        if (delivery.IsExhausted(schedule))
        {
            return SendResult.Refused(SendReasons.Interrupted);
        }

        var (recipient, reason) = await recipients.FindAsync(delivery, ct);
        if (recipient is null)
        {
            return SendResult.Refused(reason!);
        }

        var alert = new OutgoingAlert(delivery.Id, delivery.Event, delivery.Payload, recipient);
        return await senders.For(recipient.Channel).SendAsync(alert, ct);
    }
}
