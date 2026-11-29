namespace Pingra.Domain.Common;

/// <summary>
/// A well-formed email address: the spelling the user chose, and the normalized form that decides equality.
/// The format check is deliberately simple: the confirmation email is the real proof.
/// </summary>
public sealed record EmailAddress
{
    public const int MaxLength = 254;

    private EmailAddress(string value)
    {
        Value = value;
        Normalized = Normalize(value);
    }

    public string Value { get; }

    public string Normalized { get; }

    /// <summary>Null when the input is invalid; the reason is added to <paramref name="errors"/>.</summary>
    public static EmailAddress? Parse(string? value, string field, List<FieldError> errors)
    {
        var before = errors.Count;
        var text = FieldRules.Text(value, field, MaxLength, errors);
        if (errors.Count > before)
        {
            return null;
        }

        if (!HasValidFormat(text))
        {
            errors.Add(new FieldError(field, ErrorCodes.InvalidFormat, "This is not a valid email address."));
            return null;
        }

        return new EmailAddress(text);
    }

    /// <summary>Parses a single input and throws the field errors.</summary>
    public static EmailAddress Require(string? value, string field)
    {
        var errors = new List<FieldError>();
        var address = Parse(value, field, errors);
        FieldRules.ThrowIfAny(errors);
        return address!;
    }

    /// <summary>For values that were validated when they were saved. Rules may become stricter later.</summary>
    public static EmailAddress FromStorage(string value) => new(value);

    /// <summary>
    /// The only normalization rule in Pingra, also for text that is not a valid address (a sign-in attempt).
    /// </summary>
    public static string Normalize(string text) => text.Trim().ToUpperInvariant();

    public static implicit operator string(EmailAddress address) => address.Value;

    /// <summary>Enough to recognize the own address, too little to learn somebody else's: b***@example.com.</summary>
    public string Mask() => Value[..1] + "***" + Value[Value.IndexOf('@')..];

    public bool Equals(EmailAddress? other) => other is not null && Normalized == other.Normalized;

    public override int GetHashCode() => Normalized.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Value;

    private static bool HasValidFormat(string text)
    {
        var at = text.IndexOf('@');
        return at > 0
            && at == text.LastIndexOf('@')
            && at < text.Length - 1
            && text.IndexOf('.', at + 2) is var dot && dot > 0 && dot < text.Length - 1
            && !text.Any(c => char.IsWhiteSpace(c) || c is '<' or '>' or ',' or ';' or '"' or '(' or ')');
    }
}
