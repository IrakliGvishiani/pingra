using Pingra.Application.Email;
using Pingra.Domain.Alerts;
using Pingra.Domain.Common;

namespace Pingra.Application.Alerts;

/// <summary>
/// Sends alerts by email, to members only. That was checked when the channel was saved, but somebody may have left or
/// been removed since.
/// </summary>
public sealed class EmailAlertSender(IEmailSender emails, IMemberDirectory members, AlertEmail template) : IAlertSender
{
    public ChannelType Channel => ChannelType.Email;

    public async Task<SendResult> SendAsync(OutgoingAlert alert, CancellationToken ct)
    {
        var address = EmailAddress.FromStorage(alert.Recipient.Address ?? throw new ArgumentException("An email needs an address.", nameof(alert)));
        if (!await members.IsConfirmedMemberAsync(address.Normalized, ct))
        {
            return SendResult.Refused(SendReasons.RecipientNotAMember);
        }

        var message = template.Build(address.Value, alert.Event, AlertPayload.Read(alert.Payload));
        try
        {
            await emails.SendAsync(message, ct);
            return SendResult.Sent;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // The message of a mail server can contain the address.
            return SendResult.Failed(SendReasons.EmailFailed);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new OperationCanceledException(ct); // mail clients also end with other errors when they are cancelled
        }
    }
}
