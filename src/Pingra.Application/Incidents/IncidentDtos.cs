using Pingra.Domain.Incidents;

namespace Pingra.Application.Incidents;

public sealed record IncidentListItemDto(
    Guid Id,
    Guid MonitorId,
    string MonitorName,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? ResolvedAt,
    string? ResolvedReason,
    string Cause,
    int? LastStatusCode,
    int FailedChecks);

/// <summary>
/// One message about an incident. The channel is null when it was deleted meanwhile. NextAttemptAt is null when there is no
/// next attempt. LastError is a code (docs/webhooks.md).
/// </summary>
public sealed record DeliveryDto(
    Guid Id,
    Guid? ChannelId,
    string? ChannelName,
    string? ChannelType,
    string Event,
    string Status,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset? SentAt,
    string? LastError);

public sealed record IncidentDto(IncidentListItemDto Incident, IReadOnlyList<DeliveryDto> Deliveries);

public sealed record IncidentFilter(IncidentStatus? Status, Guid? MonitorId);
