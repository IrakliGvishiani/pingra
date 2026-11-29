using Pingra.Application.Common;
using Pingra.Domain.Auth;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public interface IPasswordChanger
{
    /// <summary>
    /// Sets the new password when the current one is right, and counts a failure towards the lockout otherwise.
    /// False for a wrong password and for a locked account. Must run in a transaction.
    /// </summary>
    Task<bool> TryChangeAsync(Guid userId, string currentPassword, string newPassword, CancellationToken cancellationToken);
}

/// <summary>Ends the sessions of a user, except the one the request came from.</summary>
public interface IOtherSessions
{
    Task RevokeAsync(Guid userId, string? keepTokenHash, DateTimeOffset now, CancellationToken cancellationToken);
}

public sealed class ChangePassword(
    IPasswordChanger passwords,
    IOtherSessions sessions,
    IAuthTokenStore tokenStore,
    PasswordRules rules,
    ITokenGenerator tokens,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    /// <param name="refreshToken">Identifies the session to keep. Without it every session ends.</param>
    public async Task ExecuteAsync(
        Guid userId, string? currentPassword, string? newPassword, string? refreshToken, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        if (string.IsNullOrEmpty(currentPassword))
        {
            errors.Add(new FieldError("currentPassword", ErrorCodes.Required, "This field is required."));
        }
        else if (currentPassword.Length > PasswordRules.MaxLength)
        {
            errors.Add(new FieldError("currentPassword", ErrorCodes.TooLong, $"At most {PasswordRules.MaxLength} characters are allowed."));
        }

        await rules.CheckAsync(newPassword, "newPassword", errors);
        FieldRules.ThrowIfAny(errors);

        // A result instead of an exception: the failure counter must be committed, not rolled back.
        var changed = await unitOfWork.InTransactionAsync(
            async () =>
            {
                if (!await passwords.TryChangeAsync(userId, currentPassword!, newPassword!, ct))
                {
                    return false;
                }

                var keep = string.IsNullOrEmpty(refreshToken) ? null : tokens.Hash(refreshToken);
                await sessions.RevokeAsync(userId, keep, timeProvider.GetUtcNow(), ct);
                await tokenStore.DeleteOneTimeTokensAsync(userId, OneTimeTokenPurpose.ResetPassword, ct);
                return true;
            },
            ct);

        if (!changed)
        {
            throw new DomainException(ErrorKind.Validation, ErrorCodes.WrongCurrentPassword, "The current password is wrong.");
        }
    }
}
