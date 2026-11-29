using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

/// <summary>The password policy of the account system. Independent of any account.</summary>
public interface IPasswordPolicy
{
    Task<IReadOnlyList<FieldError>> CheckAsync(string password, string field);
}

/// <summary>What every new password must satisfy: present, bounded (hashing cost) and within the policy.</summary>
public sealed class PasswordRules(IPasswordPolicy policy)
{
    public const int MaxLength = 128;

    public async Task CheckAsync(string? password, string field, List<FieldError> errors)
    {
        if (string.IsNullOrEmpty(password))
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
        }
        else if (password.Length > MaxLength)
        {
            errors.Add(new FieldError(field, ErrorCodes.TooLong, $"At most {MaxLength} characters are allowed."));
        }
        else
        {
            errors.AddRange(await policy.CheckAsync(password, field));
        }
    }
}
