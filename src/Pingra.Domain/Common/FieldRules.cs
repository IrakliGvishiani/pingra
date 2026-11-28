namespace Pingra.Domain.Common;

public static class FieldRules
{
    public const int EmailMaxLength = 254;

    /// <summary>Trims and checks a single-line text. Control characters are rejected (they end up in email subjects).</summary>
    public static string Text(string? value, string field, int maxLength, List<FieldError> errors)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
        }
        else if (text.Length > maxLength)
        {
            errors.Add(new FieldError(field, ErrorCodes.TooLong, $"At most {maxLength} characters are allowed."));
        }
        else if (text.Any(char.IsControl))
        {
            errors.Add(new FieldError(field, ErrorCodes.InvalidFormat, "Control characters are not allowed."));
        }

        return text;
    }

    /// <summary>Deliberately simple: the confirmation email is the real proof.</summary>
    public static string Email(string? value, string field, List<FieldError> errors)
    {
        var before = errors.Count;
        var email = Text(value, field, EmailMaxLength, errors);
        if (errors.Count > before)
        {
            return email;
        }

        var at = email.IndexOf('@');
        var valid = at > 0
            && at == email.LastIndexOf('@')
            && at < email.Length - 1
            && email.IndexOf('.', at + 2) is var dot && dot > 0 && dot < email.Length - 1
            && !email.Any(c => char.IsWhiteSpace(c) || c is '<' or '>' or ',' or ';' or '"' or '(' or ')');
        if (!valid)
        {
            errors.Add(new FieldError(field, ErrorCodes.InvalidFormat, "This is not a valid email address."));
        }

        return email;
    }

    public static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    public static void ThrowIfAny(List<FieldError> errors)
    {
        if (errors.Count > 0)
        {
            throw DomainException.Invalid(errors);
        }
    }
}
