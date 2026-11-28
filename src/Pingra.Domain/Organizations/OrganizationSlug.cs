using Pingra.Domain.Common;

namespace Pingra.Domain.Organizations;

public static class OrganizationSlug
{
    public const int MinLength = 3;
    public const int MaxLength = 50;

    private static readonly HashSet<string> _reserved = new(StringComparer.Ordinal)
    {
        "admin", "api", "app", "auth", "billing", "health", "help", "login", "logout", "new", "pingra", "public",
        "register", "settings", "status", "support", "www",
    };

    /// <summary>Lower-case letters, digits and single inner hyphens.</summary>
    public static string Validate(string? value, List<FieldError> errors)
    {
        var slug = value?.Trim() ?? string.Empty;
        if (slug.Length == 0)
        {
            errors.Add(new FieldError("slug", ErrorCodes.Required, "This field is required."));
        }
        else if (slug.Length is < MinLength or > MaxLength
            || !slug.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')
            || slug[0] == '-' || slug[^1] == '-' || slug.Contains("--", StringComparison.Ordinal))
        {
            errors.Add(new FieldError(
                "slug",
                ErrorCodes.InvalidFormat,
                $"Use {MinLength} to {MaxLength} lower-case letters, digits and single hyphens between them."));
        }
        else if (_reserved.Contains(slug))
        {
            errors.Add(new FieldError("slug", ErrorCodes.Reserved, "This slug is reserved."));
        }

        return slug;
    }
}
