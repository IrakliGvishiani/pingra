using System.Text.Json;
using System.Text.Json.Serialization;
using Pingra.Domain.Alerts;
using Pingra.Domain.Incidents;

namespace Pingra.Application.Alerts;

/// <summary>The message as receivers get it (docs/webhooks.md). New properties may be added; a change of meaning is a new version.</summary>
public sealed record AlertPayload(
    int Version,
    Guid DeliveryId,
    string Event,
    DateTimeOffset CreatedAt,
    AlertPayload.IncidentPart? Incident,
    AlertPayload.MonitorPart? Monitor,
    OrganizationLabel Organization)
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public sealed record IncidentPart(
        Guid Id, string Status, DateTimeOffset StartedAt, DateTimeOffset? ResolvedAt, string Cause, int? LastStatusCode, int FailedChecks)
    {
        public static IncidentPart Of(Incident incident) => new(
            incident.Id,
            incident.Status.ToString(),
            incident.StartedAt,
            incident.ResolvedAt,
            incident.Cause.ToString(),
            incident.LastStatusCode,
            incident.FailedChecks);
    }

    /// <summary>The URL has no query string: it can contain a token.</summary>
    public sealed record MonitorPart(Guid Id, string Name, string Url)
    {
        public static MonitorPart Of(Domain.Monitors.Monitor monitor) => new(monitor.Id, monitor.Name.Value, monitor.Url.WithoutQuery);
    }

    /// <exception cref="JsonException">It was not written by Write.</exception>
    public static AlertPayload Read(string json) =>
        JsonSerializer.Deserialize<AlertPayload>(json, _json) ?? throw new JsonException("The payload is empty.");

    public static string Write(
        Guid deliveryId, AlertEvent alertEvent, Incident? incident, Domain.Monitors.Monitor? monitor, OrganizationLabel organization, DateTimeOffset now) =>
        JsonSerializer.Serialize(
            new AlertPayload(
                CurrentVersion,
                deliveryId,
                alertEvent.ToString(),
                now,
                incident is null ? null : IncidentPart.Of(incident),
                monitor is null ? null : MonitorPart.Of(monitor),
                organization),
            _json);
}
