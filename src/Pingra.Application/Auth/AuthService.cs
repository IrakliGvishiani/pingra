using Microsoft.Extensions.Logging;
using Pingra.Application.Common;
using Pingra.Application.Email;
using Pingra.Domain.Auth;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public sealed partial class AuthService(
    IUserAccounts accounts,
    IAuthTokenStore store,
    ITokenGenerator tokens,
    IAccessTokenIssuer accessTokens,
    IEmailQueue emails,
    IUnitOfWork unitOfWork,
    SessionLimits limits,
    TimeProvider timeProvider,
    ILogger<AuthService> logger)
{
    public const int DisplayNameMaxLength = 100;
    public const int PasswordMaxLength = 128;

    public async Task RegisterAsync(string? email, string? password, string? displayName, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var validEmail = FieldRules.Email(email, "email", errors);
        var validName = FieldRules.Text(displayName, "displayName", DisplayNameMaxLength, errors);
        await CheckPasswordAsync(password, "password", errors);
        FieldRules.ThrowIfAny(errors);

        await accounts.CreateIfNewAsync(validEmail, validName, password!, ct);
        emails.Enqueue(new EmailJob.Confirmation(validEmail, NotifyIfConfirmed: true));
    }

    public void ResendConfirmation(string? email) =>
        emails.Enqueue(new EmailJob.Confirmation(RequireEmail(email), NotifyIfConfirmed: false));

    public void ForgotPassword(string? email) => emails.Enqueue(new EmailJob.PasswordReset(RequireEmail(email)));

    public Task ConfirmEmailAsync(string? token, CancellationToken ct) => unitOfWork.InTransactionAsync(
        async () =>
        {
            var userId = await ConsumeAsync(token, OneTimeTokenPurpose.ConfirmEmail, ct);
            await accounts.ConfirmEmailAsync(userId, ct);
            await store.DeleteOneTimeTokensAsync(userId, OneTimeTokenPurpose.ConfirmEmail, ct);
            return true;
        },
        ct);

    public async Task ResetPasswordAsync(string? token, string? newPassword, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        await CheckPasswordAsync(newPassword, "newPassword", errors);
        FieldRules.ThrowIfAny(errors);

        await unitOfWork.InTransactionAsync(
            async () =>
            {
                var userId = await ConsumeAsync(token, OneTimeTokenPurpose.ResetPassword, ct);
                await accounts.ResetPasswordAsync(userId, newPassword!, ct);
                await store.DeleteOneTimeTokensAsync(userId, OneTimeTokenPurpose.ResetPassword, ct);
                await store.DeleteOneTimeTokensAsync(userId, OneTimeTokenPurpose.ConfirmEmail, ct);
                await store.RevokeAllAsync(userId, timeProvider.GetUtcNow(), ct);
                return true;
            },
            ct);
    }

    public async Task<SessionTokens> LoginAsync(string? email, string? password, ClientInfo client, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var validEmail = FieldRules.Text(email, "email", FieldRules.EmailMaxLength, errors);
        if (string.IsNullOrEmpty(password))
        {
            errors.Add(new FieldError("password", ErrorCodes.Required, "This field is required."));
        }
        else if (password.Length > PasswordMaxLength)
        {
            errors.Add(new FieldError("password", ErrorCodes.TooLong, $"At most {PasswordMaxLength} characters are allowed."));
        }

        FieldRules.ThrowIfAny(errors);

        // Results instead of exceptions: the failure counter must be committed, not rolled back.
        // The user row stays locked, so a password reset cannot slip between the check and the new session.
        var (user, session) = await unitOfWork.InTransactionAsync<(UserAccount?, SessionTokens?)>(
            async () =>
            {
                var verified = await accounts.VerifyPasswordAsync(validEmail, password!, ct);
                if (verified is null || !verified.EmailConfirmed)
                {
                    return (verified, null);
                }

                var now = timeProvider.GetUtcNow();
                await store.DeleteExpiredAsync(verified.Id, now, ct);
                var raw = tokens.Create();
                var refresh = RefreshToken.StartFamily(verified.Id, tokens.Hash(raw), now, limits.AbsoluteLifetime, client.Ip, client.UserAgent);
                store.Add(refresh);
                return (verified, new SessionTokens(accessTokens.Issue(verified), raw, refresh.ExpiresAt));
            },
            ct);

        if (user is null)
        {
            throw new DomainException(
                ErrorKind.Unauthorized, ErrorCodes.InvalidCredentials, "The credentials are wrong or the account is temporarily locked.");
        }

        return session ?? throw new DomainException(
            ErrorKind.Forbidden, ErrorCodes.EmailNotConfirmed, "Confirm your email address before signing in.");
    }

    public async Task<SessionTokens> RefreshAsync(string? refreshToken, ClientInfo client, CancellationToken ct)
    {
        // A result instead of an exception: revoking the family must be committed.
        var session = string.IsNullOrEmpty(refreshToken)
            ? null
            : await unitOfWork.InTransactionAsync(() => RotateAsync(tokens.Hash(refreshToken), client, ct), ct);

        return session ?? throw new DomainException(
            ErrorKind.Unauthorized, ErrorCodes.InvalidRefreshToken, "The session has ended. Sign in again.");
    }

    /// <summary>Ends the session of the presented token. Unknown tokens are ignored.</summary>
    public async Task LogoutAsync(string? refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            return;
        }

        var hash = tokens.Hash(refreshToken);
        await unitOfWork.InTransactionAsync(
            async () =>
            {
                if (await store.FindRefreshTokenUserAsync(hash, ct) is { } userId
                    && await accounts.LockAsync(userId, ct)
                    && await store.FindRefreshTokenAsync(hash, ct) is { } token)
                {
                    await store.RevokeFamilyAsync(token.FamilyId, timeProvider.GetUtcNow(), ct);
                }

                return true;
            },
            ct);
    }

    public Task LogoutAllAsync(Guid userId, CancellationToken ct) => unitOfWork.InTransactionAsync(
        async () =>
        {
            await accounts.LockAsync(userId, ct);
            await store.RevokeAllAsync(userId, timeProvider.GetUtcNow(), ct);
            return true;
        },
        ct);

    private async Task<SessionTokens?> RotateAsync(string hash, ClientInfo client, CancellationToken ct)
    {
        // Lock first, then read: a concurrent refresh, logout or reset has finished by the time the token is loaded.
        if (await store.FindRefreshTokenUserAsync(hash, ct) is not { } userId || !await accounts.LockAsync(userId, ct))
        {
            return null;
        }

        var token = await store.FindRefreshTokenAsync(hash, ct);
        var user = await accounts.FindByIdAsync(userId, ct);
        if (token is null || user is null)
        {
            return null;
        }

        var successors = await store.FindIssuedForAsync(token.Id, ct);
        IReadOnlyList<RefreshToken> siblings = token.PreviousId is { } previous
            ? [.. (await store.FindIssuedForAsync(previous, ct)).Where(t => t.Id != token.Id)]
            : [];

        var now = timeProvider.GetUtcNow();
        switch (token.Evaluate(successors, siblings, now, limits.AbsoluteLifetime))
        {
            case RefreshDecision.RevokeFamily:
                LogReuse(logger, userId, token.FamilyId, client.Ip);
                await store.RevokeFamilyAsync(token.FamilyId, now, ct);
                return null;
            case RefreshDecision.Reject:
                return null;
        }

        var raw = tokens.Create();
        var next = token.IssueNext(tokens.Hash(raw), now, limits.AbsoluteLifetime, client.Ip, client.UserAgent);
        store.Add(next);
        return new SessionTokens(accessTokens.Issue(user), raw, next.ExpiresAt);
    }

    private async Task<Guid> ConsumeAsync(string? token, OneTimeTokenPurpose purpose, CancellationToken ct)
    {
        // The user row is always locked before token rows, so concurrent account operations cannot deadlock.
        var hash = string.IsNullOrEmpty(token) ? string.Empty : tokens.Hash(token);
        return await store.FindOneTimeTokenUserAsync(hash, purpose, ct) is { } userId
            && await accounts.LockAsync(userId, ct)
            && await store.ConsumeOneTimeTokenAsync(hash, purpose, timeProvider.GetUtcNow(), ct)
                ? userId
                : throw new DomainException(
                    ErrorKind.Validation, ErrorCodes.InvalidToken, "The link is invalid, expired or was already used.");
    }

    private async Task CheckPasswordAsync(string? password, string field, List<FieldError> errors)
    {
        if (string.IsNullOrEmpty(password))
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
        }
        else if (password.Length > PasswordMaxLength)
        {
            // Bounds the cost of hashing.
            errors.Add(new FieldError(field, ErrorCodes.TooLong, $"At most {PasswordMaxLength} characters are allowed."));
        }
        else
        {
            errors.AddRange(await accounts.CheckPasswordPolicyAsync(password, field));
        }
    }

    private static string RequireEmail(string? email)
    {
        var errors = new List<FieldError>();
        var valid = FieldRules.Email(email, "email", errors);
        FieldRules.ThrowIfAny(errors);
        return valid;
    }

    [LoggerMessage(EventId = 2000, Level = LogLevel.Warning, Message = "Refresh token reuse detected for user {UserId}, family {FamilyId} revoked (ip {Ip})")]
    private static partial void LogReuse(ILogger logger, Guid userId, Guid familyId, string? ip);
}
