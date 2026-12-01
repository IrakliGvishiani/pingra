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
}

public enum DeliveryStatus
{
    Pending,
    Sent,

    /// <summary>An attempt failed, there will be another one.</summary>
    Failed,
    Dead,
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

    public Guid? ChannelId { get; private set; }

    /// <summary>Only for messages about a monitor that no incident belongs to.</summary>
    public Guid? MonitorId { get; private set; }

    public Guid? RecipientUserId { get; private set; }

    public AlertEvent Event { get; private set; }

    /// <summary>JSON. Contains no secrets and no query strings.</summary>
    public string Payload { get; private set; } = string.Empty;

    public DeliveryStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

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

    public static AlertDelivery ForConfigurationError(Guid id, Monitor monitor, Guid userId, string payload, DateTimeOffset now)
    {
        var delivery = Create(id, monitor.OrganizationId, AlertEvent.ConfigurationError, payload, now);
        delivery.MonitorId = monitor.Id;
        delivery.RecipientUserId = userId;
        return delivery;
    }

    /// <summary>The payload is not for logs.</summary>
    public override string ToString() => $"{Event} delivery {Id}";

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
