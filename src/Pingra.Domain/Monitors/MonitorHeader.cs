using Pingra.Domain.Common;

namespace Pingra.Domain.Monitors;

/// <summary>An encrypted value. A type of its own, so that plain text cannot end up where it is expected.</summary>
public sealed record ProtectedValue(string Ciphertext)
{
    public override string ToString() => "***";
}

/// <summary>
/// A request header of a monitor. The domain only ever sees the encrypted form of a secret value.
/// </summary>
public sealed record MonitorHeader
{
    public const int MaxCount = 20;
    public const int MaxNameLength = 100;
    public const int MaxValueLength = 1024;

    // They are controlled by the HTTP client, or would let a monitor smuggle requests or fake browser metadata.
    private static readonly HashSet<string> _forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Transfer-Encoding", "Connection", "Upgrade", "Keep-Alive", "TE", "Trailer",
    };

    private static readonly string[] _forbiddenPrefixes = ["Proxy-", "Sec-"];

    private readonly string? _value;
    private readonly ProtectedValue? _secret;

    private MonitorHeader(string name, string? value, ProtectedValue? secret)
    {
        Name = name;
        _value = value;
        _secret = secret;
    }

    public string Name { get; }

    public bool IsSecret => _secret is not null;

    /// <summary>The value of a plain header; null for a secret one.</summary>
    public string? PlainValue => _value;

    /// <summary>The encrypted value of a secret header; null for a plain one.</summary>
    public ProtectedValue? SecretValue => _secret;

    /// <summary>Name and value must have been checked with <see cref="CheckName"/> and <see cref="CheckValue"/>.</summary>
    public static MonitorHeader Plain(string name, string value)
    {
        Require(CheckName(name, "name") is null && CheckValue(value, "value") is null);
        return new MonitorHeader(name, value, null);
    }

    public static MonitorHeader Secret(string name, ProtectedValue value)
    {
        Require(CheckName(name, "name") is null && value.Ciphertext.Length > 0);
        return new MonitorHeader(name, null, value);
    }

    /// <summary>Null when the name is allowed.</summary>
    public static FieldError? CheckName(string? name, string field)
    {
        if (string.IsNullOrEmpty(name))
        {
            return new FieldError(field, ErrorCodes.Required, "This field is required.");
        }

        if (name.Length > MaxNameLength)
        {
            return new FieldError(field, ErrorCodes.TooLong, $"At most {MaxNameLength} characters are allowed.");
        }

        if (!name.All(IsTokenCharacter))
        {
            return new FieldError(field, ErrorCodes.InvalidName, "This is not a valid header name.");
        }

        return IsForbidden(name)
            ? new FieldError(field, ErrorCodes.ForbiddenHeader, "This header cannot be set.")
            : null;
    }

    /// <summary>Null when the plain text value is allowed. Applies to secret values before they are encrypted.</summary>
    public static FieldError? CheckValue(string? value, string field)
    {
        if (string.IsNullOrEmpty(value))
        {
            return new FieldError(field, ErrorCodes.Required, "This field is required.");
        }

        if (value.Length > MaxValueLength)
        {
            return new FieldError(field, ErrorCodes.TooLong, $"At most {MaxValueLength} characters are allowed.");
        }

        // Printable ASCII and tab: no CR or LF (header injection), and nothing an HTTP client would refuse to send.
        return value.All(c => c is (>= ' ' and <= '~') or '\t')
            ? null
            : new FieldError(field, ErrorCodes.InvalidValue, "Only printable ASCII characters are allowed.");
    }

    public bool HasName(string name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

    public bool Equals(MonitorHeader? other) =>
        other is not null && HasName(other.Name) && _value == other._value && _secret == other._secret;

    public override int GetHashCode() =>
        HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Name), _value, _secret);

    /// <summary>The name only. Values of plain headers are not for logs either.</summary>
    public override string ToString() => Name;

    private static bool IsForbidden(string name) =>
        _forbidden.Contains(name) || _forbiddenPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>RFC 9110 token.</summary>
    private static bool IsTokenCharacter(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';

    private static void Require(bool valid)
    {
        if (!valid)
        {
            throw new ArgumentException("The header was not checked before it was created.");
        }
    }
}
