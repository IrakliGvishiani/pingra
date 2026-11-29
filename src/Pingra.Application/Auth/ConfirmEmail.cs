using Pingra.Application.Common;
using Pingra.Domain.Auth;

namespace Pingra.Application.Auth;

public sealed class ConfirmEmail(
    OneTimeTokenRedeemer redeemer, IMailboxOwnerActions accounts, IOneTimeTokenStore oneTimeTokens, IUnitOfWork unitOfWork)
{
    public Task ExecuteAsync(string? token, CancellationToken ct) => unitOfWork.InTransactionAsync(
        async () =>
        {
            var userId = await redeemer.RedeemAsync(token, OneTimeTokenPurpose.ConfirmEmail, ct);
            await accounts.ConfirmEmailAsync(userId, ct);
            await oneTimeTokens.DeleteAllAsync(userId, OneTimeTokenPurpose.ConfirmEmail, ct);
            return true;
        },
        ct);
}
