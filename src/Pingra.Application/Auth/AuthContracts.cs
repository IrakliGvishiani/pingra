using Pingra.Domain.Auth;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public sealed record UserAccount(Guid Id, string Email, string DisplayName, bool IsPlatformAdmin, bool EmailConfirmed);

/// <summary>User accounts (ASP.NET Core Identity behind an interface).</summary>
public interface IUserAccounts
{
    Task<UserAccount?> FindByEmailAsync(EmailAddress email, CancellationToken cancellationToken);

    Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Creates an unconfirmed account. False when the address is taken.</summary>
    Task<bool> TryCreateAsync(EmailAddress email, string displayName, string password, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces password and name of an account that is still unconfirmed and returns its id. A confirmed account stays
    /// untouched, at the same cost. Must run in a transaction: the row is locked against a concurrent confirmation.
    /// </summary>
    Task<Guid?> OverwritePendingAsync(EmailAddress email, string displayName, string password, CancellationToken cancellationToken);

    /// <summary>
    /// Verifies the password and counts failures towards the lockout. Null for an unknown user, a wrong password and a
    /// locked account alike. Must run in a transaction: the user row is locked so parallel guesses cannot bypass the counter.
    /// </summary>
    Task<UserAccount?> VerifyPasswordAsync(string email, string password, CancellationToken cancellationToken);

    /// <summary>Locks the user row for the rest of the transaction. Session changes of one user are serialized by it.</summary>
    Task<bool> LockAsync(Guid userId, CancellationToken cancellationToken);

    Task ConfirmEmailAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Sets a new password and ends a lockout. Possession of the mailbox was proven, so the email is confirmed too.</summary>
    Task ResetPasswordAsync(Guid userId, string newPassword, CancellationToken cancellationToken);
}

public interface IAuthTokenStore
{
    void Add(RefreshToken token);

    /// <summary>The owner of a token, without loading (and tracking) the token itself.</summary>
    Task<Guid?> FindRefreshTokenUserAsync(string tokenHash, CancellationToken cancellationToken);

    Task<RefreshToken?> FindRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken);

    /// <summary>All tokens issued for the given predecessor.</summary>
    Task<IReadOnlyList<RefreshToken>> FindIssuedForAsync(Guid previousId, CancellationToken cancellationToken);

    Task RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken);

    Task RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken);

    Task DeleteExpiredAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken);

    void Add(OneTimeToken token);

    Task<Guid?> FindOneTimeTokenUserAsync(string tokenHash, OneTimeTokenPurpose purpose, CancellationToken cancellationToken);

    /// <summary>Deletes a valid token. False when unknown, expired or already consumed. Atomic.</summary>
    Task<bool> ConsumeOneTimeTokenAsync(
        string tokenHash, OneTimeTokenPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken);

    Task DeleteOneTimeTokensAsync(Guid userId, OneTimeTokenPurpose purpose, CancellationToken cancellationToken);
}

public sealed record AccessToken(string Value, int ExpiresInSeconds);

public interface IAccessTokenIssuer
{
    AccessToken Issue(UserAccount user);
}

/// <summary>The refresh token leaves the server only as a cookie.</summary>
public sealed record SessionTokens(AccessToken AccessToken, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt);
