using Pingra.Application.Common;
using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public sealed class SignIn(
    IPasswordVerifier passwords, IRefreshTokenStore refreshTokens, SessionIssuer issuer, IUnitOfWork unitOfWork, TimeProvider timeProvider)
{
    public async Task<SessionTokens> ExecuteAsync(string? email, string? password, ClientInfo client, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var emailText = FieldRules.Text(email, "email", EmailAddress.MaxLength, errors);
        if (string.IsNullOrEmpty(password))
        {
            errors.Add(new FieldError("password", ErrorCodes.Required, "This field is required."));
        }
        else if (password.Length > PasswordRules.MaxLength)
        {
            errors.Add(new FieldError("password", ErrorCodes.TooLong, $"At most {PasswordRules.MaxLength} characters are allowed."));
        }

        FieldRules.ThrowIfAny(errors);

        // Results instead of exceptions: the failure counter must be committed, not rolled back.
        // The user row stays locked, so a password reset cannot slip between the check and the new session.
        var (user, session) = await unitOfWork.InTransactionAsync<(UserAccount?, SessionTokens?)>(
            async () =>
            {
                var verified = await passwords.VerifyAsync(emailText, password!, ct);
                if (verified is null || !verified.EmailConfirmed)
                {
                    return (verified, null);
                }

                var now = timeProvider.GetUtcNow();
                await refreshTokens.DeleteExpiredAsync(verified.Id, now, ct);
                return (verified, issuer.Start(verified, client, now));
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
}
