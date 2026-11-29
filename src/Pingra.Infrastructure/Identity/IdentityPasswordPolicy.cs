using Microsoft.AspNetCore.Identity;
using Pingra.Application.Auth;
using Pingra.Domain.Common;

namespace Pingra.Infrastructure.Identity;

/// <summary>Translates the validators of ASP.NET Core Identity into stable field codes.</summary>
internal sealed class IdentityPasswordPolicy(UserManager<ApplicationUser> users) : IPasswordPolicy
{
    private static readonly ApplicationUser _nobody = new();

    public async Task<IReadOnlyList<FieldError>> CheckAsync(string password, string field)
    {
        var errors = new List<FieldError>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, _nobody, password);
            errors.AddRange(result.Errors.Select(e => new FieldError(field, Code(e.Code), e.Description)));
        }

        return errors;
    }

    private static string Code(string identityCode) => identityCode switch
    {
        nameof(IdentityErrorDescriber.PasswordTooShort) => "password_too_short",
        nameof(IdentityErrorDescriber.PasswordRequiresUpper) => "password_requires_upper",
        nameof(IdentityErrorDescriber.PasswordRequiresLower) => "password_requires_lower",
        nameof(IdentityErrorDescriber.PasswordRequiresDigit) => "password_requires_digit",
        nameof(IdentityErrorDescriber.PasswordRequiresNonAlphanumeric) => "password_requires_symbol",
        _ => ErrorCodes.PasswordPolicy,
    };
}
