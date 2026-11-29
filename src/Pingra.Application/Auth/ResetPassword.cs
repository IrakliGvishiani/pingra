using Pingra.Application.Common;
using Pingra.Domain.Auth;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public sealed class ResetPassword(
    OneTimeTokenRedeemer redeemer,
    IMailboxOwnerActions accounts,
    IOneTimeTokenStore oneTimeTokens,
    ISessionRevocation sessions,
    PasswordRules rules,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task ExecuteAsync(string? token, string? newPassword, CancellationToken ct)
    {
        // Checked before the token is used up, so that a weak password can be corrected with the same link.
        var errors = new List<FieldError>();
        await rules.CheckAsync(newPassword, "newPassword", errors);
        FieldRules.ThrowIfAny(errors);

        await unitOfWork.InTransactionAsync(
            async () =>
            {
                var userId = await redeemer.RedeemAsync(token, OneTimeTokenPurpose.ResetPassword, ct);
                await accounts.ResetPasswordAsync(userId, newPassword!, ct);
                await oneTimeTokens.DeleteAllAsync(userId, OneTimeTokenPurpose.ResetPassword, ct);
                await oneTimeTokens.DeleteAllAsync(userId, OneTimeTokenPurpose.ConfirmEmail, ct);
                await sessions.RevokeAllAsync(userId, timeProvider.GetUtcNow(), ct);
                return true;
            },
            ct);
    }
}
