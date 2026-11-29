using System.Globalization;
using Pingra.Domain.Common;

namespace Pingra.Domain.Monitors;

/// <summary>
/// Which HTTP status codes count as success: up to ten comma separated codes or ranges, for example "200-299,301".
/// The web client has its own parser; tests/shared/expected-status.json keeps both equal.
/// </summary>
public sealed record ExpectedStatus
{
    public const int MaxItems = 10;
    public const int MinCode = 100;
    public const int MaxCode = 599;

    /// <summary>Ten ranges of seven characters and nine commas.</summary>
    public const int MaxCanonicalLength = 79;

    private readonly IReadOnlyList<(int From, int To)> _ranges;

    private ExpectedStatus(IReadOnlyList<(int From, int To)> ranges)
    {
        _ranges = ranges;
        Value = string.Join(',', ranges.Select(r => r.From == r.To
            ? r.From.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{r.From}-{r.To}")));
    }

    public static ExpectedStatus Default { get; } = new([(200, 299)]);

    /// <summary>The canonical form: sorted, without spaces and duplicates.</summary>
    public string Value { get; }

    /// <summary>Null when the input is invalid; the reason is added to <paramref name="errors"/>.</summary>
    public static ExpectedStatus? Parse(string? value, string field, List<FieldError> errors)
    {
        var text = TrimBlanks(value ?? string.Empty);
        if (text.Length == 0)
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
            return null;
        }

        var items = text.Split(',');
        if (items.Length > MaxItems)
        {
            errors.Add(new FieldError(field, ErrorCodes.TooManyItems, $"At most {MaxItems} codes or ranges are allowed."));
            return null;
        }

        var ranges = items.Select(ParseItem).ToList();
        if (ranges.Contains(null))
        {
            errors.Add(new FieldError(
                field, ErrorCodes.InvalidFormat, $"Use codes from {MinCode} to {MaxCode} or ranges like 200-299, separated by commas."));
            return null;
        }

        return new ExpectedStatus([.. ranges.Select(r => r!.Value).Distinct().Order()]);
    }

    /// <summary>For values that were validated when they were saved.</summary>
    public static ExpectedStatus FromStorage(string value)
    {
        var errors = new List<FieldError>();
        return Parse(value, "expectedStatus", errors) ?? throw new InvalidOperationException("The stored expected status is invalid.");
    }

    public bool Matches(int statusCode) => _ranges.Any(r => r.From <= statusCode && statusCode <= r.To);

    public bool Equals(ExpectedStatus? other) => other is not null && Value == other.Value;

    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Value;

    private static (int From, int To)? ParseItem(string item)
    {
        var parts = item.Split('-');
        if (parts.Length > 2 || ParseCode(parts[0]) is not { } from)
        {
            return null;
        }

        if (parts.Length == 1)
        {
            return (from, from);
        }

        return ParseCode(parts[1]) is { } to && from <= to ? (from, to) : null;
    }

    /// <summary>Exactly three ASCII digits. int.Parse alone would accept signs and other digits.</summary>
    private static int? ParseCode(string text)
    {
        var digits = TrimBlanks(text);
        if (digits.Length != 3 || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        var code = int.Parse(digits, CultureInfo.InvariantCulture);
        return code is >= MinCode and <= MaxCode ? code : null;
    }

    /// <summary>Only spaces and tabs, so that both parsers agree on what whitespace is.</summary>
    private static string TrimBlanks(string text) => text.Trim(' ', '\t');
}
