using Pingra.Application.Email;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public sealed class ResendConfirmation(IEmailQueue emails)
{
    public void Execute(string? email) =>
        emails.Enqueue(new EmailJob.Confirmation(EmailAddress.Require(email, "email"), NotifyIfConfirmed: false));
}
