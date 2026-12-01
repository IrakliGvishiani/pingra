using Pingra.Domain.Common;

namespace Pingra.Domain.Monitors;

/// <summary>
/// A syntactically valid http or https URL in normalized form (lower-case scheme and host, no default port, no
/// fragment). This is NOT the SSRF protection: where the URL leads is decided when a check runs, because names can
/// resolve to something else at any time.
/// </summary>
public sealed record MonitorUrl
{
    public const int MaxLength = 2048;

    private MonitorUrl(string value) => Value = value;

    public string Value { get; }

    /// <summary>Null when the input is invalid; the reason is added to <paramref name="errors"/>.</summary>
    public static MonitorUrl? Parse(string? value, string field, List<FieldError> errors)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
            return null;
        }

        if (text.Length > MaxLength)
        {
            errors.Add(TooLong(field));
            return null;
        }

        // Uri forgives a lot (backslashes, missing slashes, spaces). What is written here should be what is requested.
        if (text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')
            || !text.Contains("://", StringComparison.Ordinal)
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            errors.Add(new FieldError(field, ErrorCodes.InvalidFormat, "Use an absolute URL like https://example.com/health."));
            return null;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            errors.Add(new FieldError(field, ErrorCodes.SchemeNotAllowed, "Only http and https are allowed."));
            return null;
        }

        if (Authority(text).Contains('@'))
        {
            errors.Add(new FieldError(field, ErrorCodes.CredentialsNotAllowed, "Put credentials into a secret header instead."));
            return null;
        }

        if (string.IsNullOrEmpty(uri.Host) || uri.HostNameType is UriHostNameType.Unknown || uri.Port is < 1 or > 65535)
        {
            errors.Add(new FieldError(field, ErrorCodes.InvalidFormat, "The URL needs a valid host."));
            return null;
        }

        // Escaping and punycode can make it longer than the input.
        var normalized = Normalize(uri);
        if (normalized.Length > MaxLength)
        {
            errors.Add(TooLong(field));
            return null;
        }

        return new MonitorUrl(normalized);
    }

    /// <summary>For values that were validated when they were saved. Rules may become stricter later.</summary>
    public static MonitorUrl FromStorage(string value) => new(value);

    /// <summary>Same scheme, host and port. Both values are normalized, so case and default ports do not matter.</summary>
    public bool HasSameOrigin(MonitorUrl other) => Origin == other.Origin;

    /// <summary>For messages and logs: a query string can contain a token. There are no credentials and no fragment anyway.</summary>
    public string WithoutQuery => new Uri(Value).GetLeftPart(UriPartial.Path);

    public override string ToString() => Value;

    private string Origin => new Uri(Value).GetLeftPart(UriPartial.Authority);

    private static string Normalize(Uri uri)
    {
        // Uri.Host keeps the brackets of IPv6, IdnHost gives punycode for names.
        var host = uri.HostNameType is UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
        var port = uri.IsDefaultPort ? string.Empty : $":{uri.Port}";
        return $"{uri.Scheme}://{host}{port}{uri.PathAndQuery}";
    }

    private static string Authority(string text)
    {
        var rest = text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var end = rest.IndexOfAny(['/', '?', '#']);
        return end < 0 ? rest : rest[..end];
    }

    private static FieldError TooLong(string field) =>
        new(field, ErrorCodes.TooLong, $"At most {MaxLength} characters are allowed.");
}
