using Pingra.Application.Email;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public sealed class RequestPasswordReset(IEmailQueue emails)
{
    public void Execute(string? email) => emails.Enqueue(new EmailJob.PasswordReset(EmailAddress.Require(email, "email")));
}
