using Pingra.Domain.Common;

namespace Pingra.Domain.Organizations;

/// <summary>The address of an organization: lower-case letters, digits and single inner hyphens.</summary>
public sealed record OrganizationSlug
{
    public const int MinLength = 3;
    public const int MaxLength = 50;

    private static readonly HashSet<string> _reserved = new(StringComparer.Ordinal)
    {
        "admin", "api", "app", "auth", "billing", "health", "help", "login", "logout", "new", "pingra", "public",
        "register", "settings", "status", "support", "www",
    };

    private OrganizationSlug(string value) => Value = value;

    public string Value { get; }

    /// <summary>Null when the input is invalid; the reason is added to <paramref name="errors"/>.</summary>
    public static OrganizationSlug? Parse(string? value, string field, List<FieldError> errors)
    {
        var slug = value?.Trim() ?? string.Empty;
        if (slug.Length == 0)
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
            return null;
        }

        if (!HasValidFormat(slug))
        {
            errors.Add(new FieldError(
                field,
                ErrorCodes.InvalidFormat,
                $"Use {MinLength} to {MaxLength} lower-case letters, digits and single hyphens between them."));
            return null;
        }

        if (_reserved.Contains(slug))
        {
            errors.Add(new FieldError(field, ErrorCodes.Reserved, "This slug is reserved."));
            return null;
        }

        return new OrganizationSlug(slug);
    }

    /// <summary>For values that were validated when they were saved. Rules may become stricter later.</summary>
    public static OrganizationSlug FromStorage(string value) => new(value);

    public static implicit operator string(OrganizationSlug slug) => slug.Value;

    public override string ToString() => Value;

    private static bool HasValidFormat(string slug) =>
        slug.Length is >= MinLength and <= MaxLength
        && slug.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')
        && slug[0] != '-'
        && slug[^1] != '-'
        && !slug.Contains("--", StringComparison.Ordinal);
}
