using System.Text;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Requests;

/// <summary>Stored and serialized by name.</summary>
public enum RequestMethod
{
    GET,
    POST,
    PUT,
    PATCH,
    DELETE,
    HEAD,
    OPTIONS,
}

public enum RequestBodyType
{
    None,
    Json,
    Text,
    Form,
}

/// <summary>Limits of a request of the runner, from configuration (docs/request-runner.md).</summary>
public sealed record RequestLimits(int MaxUrlLength, int MaxHeaders, int MaxHeaderBytes, int MaxBodyBytes);

/// <summary>A header as it is sent, with the plain value. Exists only while a request runs.</summary>
public sealed record RequestHeader(string Name, string Value, bool IsSecret)
{
    /// <summary>Never sent to another origin than the one it was entered for, and never stored (ADR 0023).</summary>
    public bool StaysWithOrigin => IsSecret || SecretNames.IsSecretLike(Name);

    public override string ToString() => Name;
}

/// <summary>Which names carry credentials. Deliberately broad: a value too many that is not stored costs a retype, one too few leaks.</summary>
public static class SecretNames
{
    private static readonly string[] _parts =
        ["authorization", "cookie", "token", "secret", "password", "passwd", "key", "auth", "session", "credential", "signature"];

    public static bool IsSecretLike(string name) => _parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// What the runner may send: one of seven methods, an http or https URL, headers that the HTTP client does not own, and a body for
/// the methods that carry one. Where it may go is decided by the SSRF guard when the connection is opened, not here.
/// </summary>
public sealed record OutboundRequest
{
    /// <summary>
    /// Set by the client or by the connection, or used to smuggle requests, fake browser metadata or our own proxy's view of the
    /// caller. Accept-Encoding belongs to the client, which decompresses and counts the limit after decompression (docs/ssrf.md).
    /// </summary>
    public static readonly IReadOnlyList<string> ForbiddenHeaders =
    [
        "Host", "Content-Length", "Transfer-Encoding", "Connection", "Upgrade", "Keep-Alive", "TE", "Trailer", "Proxy-*", "Sec-*",
        "Accept-Encoding", "Expect", "Forwarded", "X-Forwarded-*", "X-Real-IP",
    ];

    public const int MaxHeaderValueLength = 8192;

    private OutboundRequest(RequestMethod method, MonitorUrl url, IReadOnlyList<RequestHeader> headers, RequestBodyType bodyType, string? body)
    {
        Method = method;
        Url = url;
        Headers = headers;
        BodyType = bodyType;
        Body = body;
    }

    public RequestMethod Method { get; private init; }

    public MonitorUrl Url { get; private init; }

    public IReadOnlyList<RequestHeader> Headers { get; private init; }

    public RequestBodyType BodyType { get; private init; }

    /// <summary>Null when there is none. Never empty: an empty body is no body.</summary>
    public string? Body { get; private init; }

    public static bool CanHaveBody(RequestMethod method) => method is RequestMethod.POST or RequestMethod.PUT or RequestMethod.PATCH or RequestMethod.DELETE;

    /// <summary>Null when anything is invalid; the reasons are added to <paramref name="errors"/>.</summary>
    public static OutboundRequest? Create(
        RequestMethod method,
        MonitorUrl? url,
        IReadOnlyList<RequestHeader> headers,
        RequestBodyType bodyType,
        string? body,
        RequestLimits limits,
        List<FieldError> errors)
    {
        var before = errors.Count;
        if (url is not null && url.Value.Length > limits.MaxUrlLength)
        {
            errors.Add(new FieldError("url", ErrorCodes.TooLong, $"At most {limits.MaxUrlLength} characters are allowed."));
        }

        CheckHeaders(headers, limits, errors);
        body = string.IsNullOrEmpty(body) || bodyType is RequestBodyType.None ? null : body;
        if (body is not null && !CanHaveBody(method))
        {
            errors.Add(new FieldError("body", ErrorCodes.NotAllowedForMethod, $"{method} requests have no body."));
        }
        else if (body is not null && Encoding.UTF8.GetByteCount(body) > limits.MaxBodyBytes)
        {
            errors.Add(new FieldError("body", ErrorCodes.TooLong, $"At most {limits.MaxBodyBytes} bytes are allowed."));
        }

        return errors.Count > before || url is null
            ? null
            : new OutboundRequest(method, url, headers, body is null ? RequestBodyType.None : bodyType, body);
    }

    public static bool IsForbiddenHeader(string name) => ForbiddenHeaders.Any(f => f.EndsWith('*')
        ? name.StartsWith(f[..^1], StringComparison.OrdinalIgnoreCase)
        : name.Equals(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>307 and 308 would send the body again. Another origin never gets it, so such a redirect is not followed.</summary>
    public bool WouldTakeBodyTo(MonitorUrl target, int status) => Body is not null && status is 307 or 308 && !Url.HasSameOrigin(target);

    /// <summary>
    /// The request after a redirect, as browsers do it: 303 becomes GET (HEAD stays), 301 and 302 turn POST into GET, 307 and 308
    /// keep everything. Another origin gets neither credentials nor the body, and what was dropped does not come back.
    /// </summary>
    public OutboundRequest RedirectedTo(MonitorUrl target, int status)
    {
        var becomesGet = (status is 303 && Method is not RequestMethod.HEAD) || (status is 301 or 302 && Method is RequestMethod.POST);
        var sameOrigin = Url.HasSameOrigin(target);
        var keepsBody = !becomesGet && sameOrigin;
        return this with
        {
            Url = target,
            Method = becomesGet ? RequestMethod.GET : Method,
            Body = keepsBody ? Body : null,
            BodyType = keepsBody ? BodyType : RequestBodyType.None,
            Headers = sameOrigin ? Headers : [.. Headers.Where(h => !h.StaysWithOrigin)],
        };
    }

    /// <summary>URL, headers and body may contain credentials.</summary>
    public override string ToString() => $"{nameof(OutboundRequest)} {Method}";

    private static void CheckHeaders(IReadOnlyList<RequestHeader> headers, RequestLimits limits, List<FieldError> errors)
    {
        if (headers.Count > limits.MaxHeaders)
        {
            errors.Add(new FieldError("headers", ErrorCodes.TooMany, $"At most {limits.MaxHeaders} headers are allowed."));
            return;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bytes = 0;
        for (var i = 0; i < headers.Count; i++)
        {
            var (name, value) = (headers[i].Name, headers[i].Value);
            var nameError = MonitorHeader.CheckName(name, $"headers[{i}].name")
                ?? (IsForbiddenHeader(name) ? new FieldError($"headers[{i}].name", ErrorCodes.ForbiddenHeader, "This header cannot be set.") : null)
                ?? (names.Add(name) ? null : new FieldError($"headers[{i}].name", ErrorCodes.DuplicateName, "This name is used more than once."));
            if (nameError is not null)
            {
                errors.Add(nameError);
            }

            if (CheckValue(value, $"headers[{i}].value") is { } valueError)
            {
                errors.Add(valueError);
            }

            bytes += (name?.Length ?? 0) + (value?.Length ?? 0) + 4; // ": " and CR LF
        }

        if (bytes > limits.MaxHeaderBytes)
        {
            errors.Add(new FieldError("headers", ErrorCodes.TooLong, $"The headers may have at most {limits.MaxHeaderBytes} bytes together."));
        }
    }

    private static FieldError? CheckValue(string? value, string field)
    {
        if (value is null)
        {
            return new FieldError(field, ErrorCodes.Required, "This field is required.");
        }

        if (value.Length > MaxHeaderValueLength)
        {
            return new FieldError(field, ErrorCodes.TooLong, $"At most {MaxHeaderValueLength} characters are allowed.");
        }

        // Printable ASCII and tab: no CR or LF (header injection), and nothing an HTTP client would refuse to send.
        return value.All(c => c is (>= ' ' and <= '~') or '\t')
            ? null
            : new FieldError(field, ErrorCodes.InvalidValue, "Only printable ASCII characters are allowed.");
    }
}
