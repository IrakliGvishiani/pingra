using Pingra.Application.Common;
using Pingra.Application.Email;
using Pingra.Domain.Auth;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

/// <summary>Behaves the same for new, pending and confirmed addresses as far as the caller can see.</summary>
public sealed class RegisterAccount(
    IAccountRegistration accounts, IOneTimeTokenStore oneTimeTokens, PasswordRules rules, IEmailQueue emails, IUnitOfWork unitOfWork)
{
    public async Task ExecuteAsync(string? email, string? password, string? displayName, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var address = EmailAddress.Parse(email, "email", errors);
        var name = FieldRules.Text(displayName, "displayName", UserAccount.DisplayNameMaxLength, errors);
        await rules.CheckAsync(password, "password", errors);
        FieldRules.ThrowIfAny(errors);

        if (!await accounts.TryCreateAsync(address!, name, password!, ct))
        {
            await unitOfWork.InTransactionAsync(
                async () =>
                {
                    // The links die together with the password they would have activated.
                    if (await accounts.OverwritePendingAsync(address!, name, password!, ct) is { } userId)
                    {
                        await oneTimeTokens.DeleteAllAsync(userId, OneTimeTokenPurpose.ConfirmEmail, ct);
                    }

                    return true;
                },
                ct);
        }

        emails.Enqueue(new EmailJob.Confirmation(address!, NotifyIfConfirmed: true));
    }
}
