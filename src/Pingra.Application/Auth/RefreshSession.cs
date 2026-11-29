using Microsoft.Extensions.Logging;
using Pingra.Application.Common;
using Pingra.Domain.Auth;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public sealed partial class RefreshSession(
    IRefreshTokenStore refreshTokens,
    ISessionRevocation sessions,
    IAccountReader accounts,
    IAccountLock accountLock,
    SessionIssuer issuer,
    SessionLimits limits,
    ITokenGenerator tokens,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<RefreshSession> logger)
{
    public async Task<SessionTokens> ExecuteAsync(string? refreshToken, ClientInfo client, CancellationToken ct)
    {
        // A result instead of an exception: revoking the family must be committed.
        var session = string.IsNullOrEmpty(refreshToken)
            ? null
            : await unitOfWork.InTransactionAsync(() => RotateAsync(tokens.Hash(refreshToken), client, ct), ct);

        return session ?? throw new DomainException(
            ErrorKind.Unauthorized, ErrorCodes.InvalidRefreshToken, "The session has ended. Sign in again.");
    }

    private async Task<SessionTokens?> RotateAsync(string hash, ClientInfo client, CancellationToken ct)
    {
        // Lock first, then read: a concurrent refresh, logout or reset has finished by the time the token is loaded.
        if (await refreshTokens.FindUserAsync(hash, ct) is not { } userId || !await accountLock.LockAsync(userId, ct))
        {
            return null;
        }

        var token = await refreshTokens.FindAsync(hash, ct);
        var user = await accounts.FindByIdAsync(userId, ct);
        if (token is null || user is null)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        switch (await EvaluateAsync(token, now, ct))
        {
            case RefreshDecision.RevokeFamily:
                LogReuse(logger, userId, token.FamilyId, client.Ip);
                await sessions.RevokeFamilyAsync(token.FamilyId, now, ct);
                return null;
            case RefreshDecision.Reject:
                return null;
            default:
                return issuer.Continue(user, token, client, now);
        }
    }

    private async Task<RefreshDecision> EvaluateAsync(RefreshToken token, DateTimeOffset now, CancellationToken ct)
    {
        var successors = await refreshTokens.FindIssuedForAsync(token.Id, ct);
        IReadOnlyList<RefreshToken> siblings = token.PreviousId is { } previous
            ? [.. (await refreshTokens.FindIssuedForAsync(previous, ct)).Where(t => t.Id != token.Id)]
            : [];
        return token.Evaluate(successors, siblings, now, limits.AbsoluteLifetime);
    }

    [LoggerMessage(EventId = 2000, Level = LogLevel.Warning, Message = "Refresh token reuse detected for user {UserId}, family {FamilyId} revoked (ip {Ip})")]
    private static partial void LogReuse(ILogger logger, Guid userId, Guid familyId, string? ip);
}
