namespace Pingra.Domain.Common;

public static class FieldRules
{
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

    public static void ThrowIfAny(List<FieldError> errors)
    {
        if (errors.Count > 0)
        {
            throw DomainException.Invalid(errors);
        }
    }
}
