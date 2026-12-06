using Pingra.Domain.Alerts;
using Pingra.Domain.Incidents;

namespace Pingra.Application.Alerts;

/// <summary>Writes messages to the outbox, in the transaction of its caller. Sending is the job of the dispatcher.</summary>
public sealed class AlertEnqueuer(IAlertOutbox outbox, IAlertAudience audience)
{
    /// <summary>One message for each enabled channel of the monitor that did not get this one yet.</summary>
    public async Task EnqueueAsync(Incident incident, Monitor monitor, AlertEvent alertEvent, DateTimeOffset now, CancellationToken ct)
    {
        var channels = await audience.FindChannelsAsync(monitor.Id, incident.Id, alertEvent, ct);
        if (channels.Count == 0)
        {
            return;
        }

        var organization = await audience.DescribeOrganizationAsync(ct);
        foreach (var channelId in channels)
        {
            var id = AlertDelivery.NewId(now);
            var payload = AlertPayload.Write(id, alertEvent, incident, monitor, organization, now);
            outbox.Add(AlertDelivery.ForIncident(id, incident, channelId, alertEvent, payload, now));
        }
    }

    public async Task<AlertDelivery> EnqueueTestAsync(AlertChannel channel, DateTimeOffset now, CancellationToken ct)
    {
        var id = AlertDelivery.NewId(now);
        var payload = AlertPayload.Write(id, AlertEvent.Test, null, null, await audience.DescribeOrganizationAsync(ct), now);
        var delivery = AlertDelivery.ForTest(id, channel, payload, now);
        outbox.Add(delivery);
        return delivery;
    }

    /// <summary>One message for each Owner and Admin. They are the ones who can enter a secret again and know the keys.</summary>
    public Task EnqueueConfigurationErrorAsync(Monitor monitor, DateTimeOffset now, CancellationToken ct) =>
        EnqueueForManagersAsync(monitor, AlertEvent.ConfigurationError, now, ct);

    /// <summary>The all-clear, to the Owners and Admins of now (who may differ from those told at the beginning).</summary>
    public Task EnqueueConfigurationFixedAsync(Monitor monitor, DateTimeOffset now, CancellationToken ct) =>
        EnqueueForManagersAsync(monitor, AlertEvent.ConfigurationFixed, now, ct);

    private async Task EnqueueForManagersAsync(Monitor monitor, AlertEvent alertEvent, DateTimeOffset now, CancellationToken ct)
    {
        var organization = await audience.DescribeOrganizationAsync(ct);
        foreach (var userId in await audience.FindManagersAsync(ct))
        {
            var id = AlertDelivery.NewId(now);
            var payload = AlertPayload.Write(id, alertEvent, null, monitor, organization, now);
            outbox.Add(AlertDelivery.ForConfiguration(id, monitor, userId, alertEvent, payload, now));
        }
    }
}
