using Pingra.Domain.Common;
using Pingra.Domain.Incidents;

namespace Pingra.Domain.Alerts;

public enum AlertEvent
{
    Opened,
    Resolved,
    Test,

    /// <summary>Pingra cannot read the secret settings of a monitor. For Owners and Admins, not for channels.</summary>
    ConfigurationError,

    /// <summary>The episode of a ConfigurationError ended: the monitor is checked again. For the same people.</summary>
    ConfigurationFixed,
}

public enum DeliveryStatus
{
    Pending,
    Sent,

    /// <summary>An attempt failed, there will be another one.</summary>
    Failed,
    Dead,
}

/// <summary>What the end of an attempt did to a delivery.</summary>
public enum DeliveryCompletion
{
    Sent,
    WillRetry,
    Dead,

    /// <summary>The delivery does not exist any more.</summary>
    Gone,

    /// <summary>Somebody else claimed it meanwhile. Nothing is changed.</summary>
    LeaseLost,
}

/// <summary>
/// One message of the outbox. It goes to a channel, or to one person when Pingra itself has something to say. The
/// payload is made once, so that every attempt sends the same. The id is stable and tells receivers about repeats.
/// </summary>
public sealed class AlertDelivery : ITenantEntity
{
    private AlertDelivery()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public Guid? IncidentId { get; private set; }

    /// <summary>Null for messages to a person, and after the channel was deleted.</summary>
    public Guid? ChannelId { get; private set; }

    /// <summary>Only for messages about a monitor that no incident belongs to.</summary>
    public Guid? MonitorId { get; private set; }

    public Guid? RecipientUserId { get; private set; }

    public AlertEvent Event { get; private set; }

    /// <summary>JSON. Contains no secrets and no query strings.</summary>
    public string Payload { get; private set; } = string.Empty;

    public DeliveryStatus Status { get; private set; }

    /// <summary>
    /// Attempts that ended, and those whose worker died: the claim that finds an expired lease counts it, so that a delivery that
    /// kills its worker does not go on forever.
    /// </summary>
    public int Attempts { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>The reason of the last attempt, a code. Null when it was sent.</summary>
    public string? LastError { get; private set; }

    public string? LeaseOwner { get; private set; }

    public DateTimeOffset? LeaseUntil { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>The payload contains the id, so it is needed before the delivery.</summary>
    public static Guid NewId(DateTimeOffset now) => Guid.CreateVersion7(now);

    public static AlertDelivery ForIncident(
        Guid id, Incident incident, Guid channelId, AlertEvent alertEvent, string payload, DateTimeOffset now)
    {
        if (alertEvent is not (AlertEvent.Opened or AlertEvent.Resolved))
        {
            throw new ArgumentException("An incident is opened or resolved.", nameof(alertEvent));
        }

        var delivery = Create(id, incident.OrganizationId, alertEvent, payload, now);
        delivery.IncidentId = incident.Id;
        delivery.ChannelId = channelId;
        return delivery;
    }

    public static AlertDelivery ForTest(Guid id, AlertChannel channel, string payload, DateTimeOffset now)
    {
        var delivery = Create(id, channel.OrganizationId, AlertEvent.Test, payload, now);
        delivery.ChannelId = channel.Id;
        return delivery;
    }

    /// <summary>A message about the secrets of a monitor (ConfigurationError or ConfigurationFixed) to one Owner or Admin.</summary>
    public static AlertDelivery ForConfiguration(Guid id, Monitor monitor, Guid userId, AlertEvent alertEvent, string payload, DateTimeOffset now)
    {
        if (alertEvent is not (AlertEvent.ConfigurationError or AlertEvent.ConfigurationFixed))
        {
            throw new ArgumentOutOfRangeException(nameof(alertEvent), alertEvent, "Only messages about secret settings go to a person.");
        }

        var delivery = Create(id, monitor.OrganizationId, alertEvent, payload, now);
        delivery.MonitorId = monitor.Id;
        delivery.RecipientUserId = userId;
        return delivery;
    }

    /// <summary>The end of a lease tells this claim from every other one, also of the same worker.</summary>
    public bool IsHeldBy(string worker, DateTimeOffset leaseUntil) =>
        Status is DeliveryStatus.Pending or DeliveryStatus.Failed && LeaseOwner == worker && LeaseUntil == leaseUntil;

    /// <summary>No attempt is left, because workers died during the last ones. It must not be sent.</summary>
    public bool IsExhausted(RetrySchedule schedule) => Attempts >= schedule.MaxAttempts;

    /// <summary>
    /// Records an attempt. A lease that has ended still counts while nobody else took it: what was sent is better recorded
    /// than sent again.
    /// </summary>
    public DeliveryCompletion Complete(string worker, DateTimeOffset leaseUntil, SendResult result, RetrySchedule schedule, DateTimeOffset now)
    {
        if (!IsHeldBy(worker, leaseUntil))
        {
            return DeliveryCompletion.LeaseLost;
        }

        LeaseOwner = null;
        LeaseUntil = null;
        LastError = result.Reason;
        if (result.Status is SendStatus.Refused)
        {
            return Bury(); // nothing was attempted
        }

        Attempts++;
        if (result.Status is SendStatus.Sent)
        {
            Status = DeliveryStatus.Sent;
            SentAt = now;
            return DeliveryCompletion.Sent;
        }

        if (result.Status is SendStatus.Rejected || schedule.DelayAfter(Attempts) is not { } delay)
        {
            return Bury();
        }

        Status = DeliveryStatus.Failed;
        NextAttemptAt = now + (result.RetryAfter > delay ? result.RetryAfter.Value : delay);
        return DeliveryCompletion.WillRetry;
    }

    /// <summary>The payload is not for logs.</summary>
    public override string ToString() => $"{Event} delivery {Id}";

    private DeliveryCompletion Bury()
    {
        Status = DeliveryStatus.Dead;
        return DeliveryCompletion.Dead;
    }

    private static AlertDelivery Create(Guid id, Guid organizationId, AlertEvent alertEvent, string payload, DateTimeOffset now) => new()
    {
        Id = id,
        OrganizationId = organizationId,
        Event = alertEvent,
        Payload = payload,
        Status = DeliveryStatus.Pending,
        NextAttemptAt = now,
        CreatedAt = now,
    };
}
