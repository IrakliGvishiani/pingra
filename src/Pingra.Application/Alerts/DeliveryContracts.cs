using Pingra.Domain.Alerts;
using Pingra.Domain.Monitors;

namespace Pingra.Application.Alerts;

/// <summary>
/// A delivery this worker may send now, and the tenant to enter for it. The end of the lease also identifies this claim:
/// the next one has another.
/// </summary>
public sealed record ClaimedDelivery(Guid Id, Guid OrganizationId, DateTimeOffset LeaseUntil);

/// <summary>The outbox of all organizations. Works across tenants, so it returns ids only and never content.</summary>
public interface IDeliveryLeases
{
    /// <summary>Takes due deliveries that nobody else holds, the oldest first. Atomic: two workers never get the same one.</summary>
    Task<IReadOnlyList<ClaimedDelivery>> ClaimAsync(string workerId, int limit, DateTimeOffset now, TimeSpan lease, CancellationToken ct);

    /// <summary>Gives everything back that this worker still holds.</summary>
    Task<int> ReleaseAllAsync(string workerId, CancellationToken ct);
}

public interface IDeliveryLock
{
    /// <summary>Locks the row for the transaction. False when the delivery does not exist (any more).</summary>
    Task<bool> LockAsync(Guid deliveryId, CancellationToken ct);
}

/// <summary>Subject to the tenant query filters.</summary>
public interface IDeliveries
{
    /// <summary>A snapshot to send. Null when it does not exist (any more).</summary>
    Task<AlertDelivery?> ReadAsync(Guid id, CancellationToken ct);

    /// <summary>To change it. Null when it does not exist (any more).</summary>
    Task<AlertDelivery?> FindAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Where a message goes. The URL of a webhook and its secret are still encrypted: the sender decrypts them when it sends,
/// so nothing before it can log or store them.
/// </summary>
public sealed record AlertRecipient(ChannelType Channel, string? Address, ProtectedValue? Url, ProtectedValue? SigningSecret)
{
    public static AlertRecipient Of(AlertChannel channel) => channel.Type is ChannelType.Email
        ? Email(channel.Target)
        : new(channel.Type, null, channel.TargetCiphertext, channel.SigningSecret);

    public static AlertRecipient Email(string address) => new(ChannelType.Email, address, null, null);

    public override string ToString() => $"{Channel} recipient";
}

/// <summary>One message for one recipient. Every attempt has the same id and the same payload.</summary>
public sealed record OutgoingAlert(Guid DeliveryId, AlertEvent Event, string Payload, AlertRecipient Recipient)
{
    public override string ToString() => $"{Event} alert {DeliveryId}";
}

/// <summary>Sends messages over one type of channel. A new type is a new implementation.</summary>
public interface IAlertSender
{
    ChannelType Channel { get; }

    /// <summary>
    /// Tries once, and reports every failure of the network or of the other side as a result. Throws an
    /// OperationCanceledException when <paramref name="ct"/> is cancelled.
    /// </summary>
    Task<SendResult> SendAsync(OutgoingAlert alert, CancellationToken ct);
}

/// <summary>One sender for each type of channel.</summary>
public sealed class AlertSenders(IEnumerable<IAlertSender> senders)
{
    private readonly Dictionary<ChannelType, IAlertSender> _byChannel = senders.ToDictionary(s => s.Channel);

    public IAlertSender For(ChannelType channel) => _byChannel[channel];
}
