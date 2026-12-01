using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Alerts;

/// <summary>Queues a test message. The row lock of the mutation decides between parallel requests.</summary>
public sealed class TestChannel(
    OrganizationMutation mutation, IAlertChannels channels, AlertEnqueuer alerts, AuditTrail audit, TimeProvider timeProvider)
{
    public Task<ChannelTestDto> ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageChannels,
        async (_, _) =>
        {
            var channel = await channels.FindAsync(id, ct) ?? throw ChannelErrors.NotFound();
            var now = timeProvider.GetUtcNow();
            channel.RequestTest(now);
            var delivery = await alerts.EnqueueTestAsync(channel, now, ct);
            audit.Record("channel.tested", "channel", channel.Id);
            return ChannelTestDto.From(delivery);
        },
        ct);
}
