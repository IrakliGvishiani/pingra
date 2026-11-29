using Pingra.Domain.Auth;

namespace Pingra.Application.Auth;

public interface IRefreshTokenStore
{
    void Add(RefreshToken token);

    /// <summary>The owner of a token, without loading (and tracking) the token itself.</summary>
    Task<Guid?> FindUserAsync(string tokenHash, CancellationToken cancellationToken);

    Task<RefreshToken?> FindAsync(string tokenHash, CancellationToken cancellationToken);

    /// <summary>All tokens issued for the given predecessor.</summary>
    Task<IReadOnlyList<RefreshToken>> FindIssuedForAsync(Guid previousId, CancellationToken cancellationToken);

    Task DeleteExpiredAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface ISessionRevocation
{
    Task RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken cancellationToken);

    Task RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Revokes everything except the family of the given token. Without a match everything is revoked.</summary>
    Task RevokeOthersAsync(Guid userId, string? keepTokenHash, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IOneTimeTokenStore
{
    void Add(OneTimeToken token);

    Task<Guid?> FindUserAsync(string tokenHash, OneTimeTokenPurpose purpose, CancellationToken cancellationToken);

    /// <summary>Deletes a valid token. False when unknown, expired or already consumed. Atomic.</summary>
    Task<bool> ConsumeAsync(string tokenHash, OneTimeTokenPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken);

    Task DeleteAllAsync(Guid userId, OneTimeTokenPurpose purpose, CancellationToken cancellationToken);
}

public sealed record AccessToken(string Value, int ExpiresInSeconds);

public interface IAccessTokenIssuer
{
    AccessToken Issue(UserAccount user);
}

/// <summary>The refresh token leaves the server only as a cookie.</summary>
public sealed record SessionTokens(AccessToken AccessToken, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt);
