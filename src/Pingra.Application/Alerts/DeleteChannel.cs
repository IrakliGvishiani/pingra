using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Alerts;

public sealed class DeleteChannel(OrganizationMutation mutation, IAlertChannels channels, IAlertOutbox outbox, AuditTrail audit, TimeProvider timeProvider)
{
    public Task ExecuteAsync(Guid id, CancellationToken ct) => mutation.RunAsync(
        OrganizationAction.ManageChannels,
        async (_, _) =>
        {
            var channel = await channels.FindAsync(id, ct) ?? throw ChannelErrors.NotFound();
            await outbox.RetireChannelAsync(id, timeProvider.GetUtcNow(), ct);
            channels.Remove(channel);
            audit.Record("channel.deleted", "channel", channel.Id);
            return true;
        },
        ct);
}
