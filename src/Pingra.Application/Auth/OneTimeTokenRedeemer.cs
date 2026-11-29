using Pingra.Application.Common;
using Pingra.Domain.Auth;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

/// <summary>Turns the token of an email link into the user it was sent to, once.</summary>
public sealed class OneTimeTokenRedeemer(
    IOneTimeTokenStore store, IAccountLock accountLock, ITokenGenerator tokens, TimeProvider timeProvider)
{
    /// <summary>Must run in a transaction. The user row stays locked.</summary>
    public async Task<Guid> RedeemAsync(string? token, OneTimeTokenPurpose purpose, CancellationToken ct)
    {
        // The user row is always locked before token rows, so concurrent account operations cannot deadlock.
        var hash = string.IsNullOrEmpty(token) ? string.Empty : tokens.Hash(token);
        return await store.FindUserAsync(hash, purpose, ct) is { } userId
            && await accountLock.LockAsync(userId, ct)
            && await store.ConsumeAsync(hash, purpose, timeProvider.GetUtcNow(), ct)
                ? userId
                : throw new DomainException(
                    ErrorKind.Validation, ErrorCodes.InvalidToken, "The link is invalid, expired or was already used.");
    }
}
