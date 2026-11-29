using Pingra.Application.Common;

namespace Pingra.Application.Auth;

/// <summary>Ends the session of the presented token. Unknown tokens are ignored.</summary>
public sealed class SignOut(
    IRefreshTokenStore refreshTokens,
    ISessionRevocation sessions,
    IAccountLock accountLock,
    ITokenGenerator tokens,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task ExecuteAsync(string? refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            return;
        }

        var hash = tokens.Hash(refreshToken);
        await unitOfWork.InTransactionAsync(
            async () =>
            {
                if (await refreshTokens.FindUserAsync(hash, ct) is { } userId
                    && await accountLock.LockAsync(userId, ct)
                    && await refreshTokens.FindAsync(hash, ct) is { } token)
                {
                    await sessions.RevokeFamilyAsync(token.FamilyId, timeProvider.GetUtcNow(), ct);
                }

                return true;
            },
            ct);
    }
}
