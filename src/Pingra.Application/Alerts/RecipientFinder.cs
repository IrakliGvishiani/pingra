using Pingra.Domain.Alerts;

namespace Pingra.Application.Alerts;

/// <summary>Where a delivery goes at this moment. The channel may have been changed, disabled or deleted since it was written.</summary>
public sealed class RecipientFinder(IAlertChannels channels, IMemberDirectory members)
{
    /// <summary>Either a recipient or the reason why there is none any more.</summary>
    public async Task<(AlertRecipient? Recipient, string? Reason)> FindAsync(AlertDelivery delivery, CancellationToken ct)
    {
        if (delivery.RecipientUserId is { } userId)
        {
            return await members.FindManagerAddressAsync(userId, ct) is { } address
                ? (AlertRecipient.Email(address), null)
                : (null, SendReasons.RecipientNotAMember);
        }

        // A deleted channel leaves its deliveries behind without a channel.
        var channel = delivery.ChannelId is { } channelId ? await channels.FindAsync(channelId, ct) : null;
        return channel is { IsEnabled: true } ? (AlertRecipient.Of(channel), null) : (null, SendReasons.ChannelDisabled);
    }
}
