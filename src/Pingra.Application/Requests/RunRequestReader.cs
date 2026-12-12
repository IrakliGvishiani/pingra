using System.Text;
using System.Text.Json;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Requests;

namespace Pingra.Application.Requests;

/// <summary>
/// Turns the input of a run into a request: query parameters are appended to the URL, auth helpers become a secret Authorization
/// header, form fields are encoded. The rules of the request itself belong to <see cref="OutboundRequest"/>.
/// </summary>
public sealed class RunRequestReader(RequestRunnerLimits limits)
{
    /// <exception cref="DomainException">Validation failed; every problem is a field error.</exception>
    public OutboundRequest Read(RunRequestInput input)
    {
        var errors = new List<FieldError>();
        var method = ReadMethod(input.Method, errors);
        var url = ReadUrl(input.Url, input.Query ?? [], errors);
        var headers = ReadHeaders(input.Headers ?? [], input.Auth, errors);
        var (bodyType, body) = ReadBody(input.Body, errors);
        var request = method is { } m ? OutboundRequest.Create(m, url, headers, bodyType, body, limits.Request, errors) : null;
        FieldRules.ThrowIfAny(errors);
        return request!;
    }

    private static RequestMethod? ReadMethod(string? value, List<FieldError> errors)
    {
        // By exact name only; Enum.TryParse alone would also accept numbers and other cases.
        if (Enum.TryParse<RequestMethod>(value, out var method) && method.ToString() == value)
        {
            return method;
        }

        errors.Add(new FieldError("method", ErrorCodes.InvalidValue, $"Must be one of {string.Join(", ", Enum.GetNames<RequestMethod>())}."));
        return null;
    }

    private MonitorUrl? ReadUrl(string? value, IReadOnlyList<NameValueInput?> query, List<FieldError> errors)
    {
        if (query.Count > limits.MaxQueryParameters)
        {
            errors.Add(new FieldError("query", ErrorCodes.TooMany, $"At most {limits.MaxQueryParameters} query parameters are allowed."));
            return null;
        }

        var pairs = new List<string>();
        for (var i = 0; i < query.Count; i++)
        {
            if (string.IsNullOrEmpty(query[i]?.Name))
            {
                errors.Add(new FieldError($"query[{i}].name", ErrorCodes.Required, "This field is required."));
                continue;
            }

            pairs.Add($"{Uri.EscapeDataString(query[i]!.Name!)}={Uri.EscapeDataString(query[i]!.Value ?? string.Empty)}");
        }

        var text = value?.Trim();
        if (pairs.Count > 0 && !string.IsNullOrEmpty(text))
        {
            var fragment = text.IndexOf('#', StringComparison.Ordinal);
            text = fragment < 0 ? text : text[..fragment];
            text += (text.Contains('?', StringComparison.Ordinal) ? "&" : (HasPath(text) ? "?" : "/?")) + string.Join('&', pairs);
        }

        return MonitorUrl.Parse(text, "url", errors);
    }

    private static bool HasPath(string url)
    {
        var scheme = url.IndexOf("://", StringComparison.Ordinal);
        return scheme >= 0 && url.IndexOf('/', scheme + 3) >= 0;
    }

    private static List<RequestHeader> ReadHeaders(IReadOnlyList<NameValueInput?> inputs, RunAuthInput? auth, List<FieldError> errors)
    {
        var headers = inputs.Select(h => new RequestHeader(h?.Name ?? string.Empty, h?.Value!, h?.IsSecret == true)).ToList();
        if (ReadAuth(auth, errors) is not { } authorization)
        {
            return headers;
        }

        if (headers.Any(h => h.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add(new FieldError("auth", ErrorCodes.DuplicateName, "Use either an Authorization header or an auth helper."));
            return headers;
        }

        headers.Add(new RequestHeader("Authorization", authorization, true));
        return headers;
    }

    private static string? ReadAuth(RunAuthInput? auth, List<FieldError> errors)
    {
        switch (auth?.Type)
        {
            case null or "none":
                return null;
            case "bearer" when string.IsNullOrEmpty(auth.Token):
                errors.Add(new FieldError("auth.token", ErrorCodes.Required, "This field is required."));
                return null;
            case "bearer":
                return $"Bearer {auth.Token}";
            case "basic" when string.IsNullOrEmpty(auth.Username):
                errors.Add(new FieldError("auth.username", ErrorCodes.Required, "This field is required."));
                return null;
            case "basic" when auth.Username.Contains(':', StringComparison.Ordinal):
                errors.Add(new FieldError("auth.username", ErrorCodes.InvalidValue, "A user name for basic authentication cannot contain a colon."));
                return null;
            case "basic":
                return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.Username}:{auth.Password}"));
            default:
                errors.Add(new FieldError("auth.type", ErrorCodes.InvalidValue, "Must be one of none, bearer, basic."));
                return null;
        }
    }

    private static (RequestBodyType Type, string? Body) ReadBody(RunBodyInput? input, List<FieldError> errors)
    {
        switch (input?.Type)
        {
            case null or "none":
                return (RequestBodyType.None, null);
            case "text":
                return (RequestBodyType.Text, input.Content);
            case "json":
                return (RequestBodyType.Json, IsJson(input.Content) ? input.Content : Invalid("body.content", "This is not valid JSON.", errors));
            case "form":
                return (RequestBodyType.Form, Form(input.Form ?? [], errors));
            default:
                errors.Add(new FieldError("body.type", ErrorCodes.InvalidValue, "Must be one of none, json, text, form."));
                return (RequestBodyType.None, null);
        }
    }

    private static bool IsJson(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return true; // no body
        }

        try
        {
            using var _ = JsonDocument.Parse(content);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? Invalid(string field, string message, List<FieldError> errors)
    {
        errors.Add(new FieldError(field, ErrorCodes.InvalidFormat, message));
        return null;
    }

    /// <summary>application/x-www-form-urlencoded, spaces as "+".</summary>
    private static string? Form(IReadOnlyList<NameValueInput?> fields, List<FieldError> errors)
    {
        var pairs = new List<string>();
        for (var i = 0; i < fields.Count; i++)
        {
            if (string.IsNullOrEmpty(fields[i]?.Name))
            {
                errors.Add(new FieldError($"body.form[{i}].name", ErrorCodes.Required, "This field is required."));
                continue;
            }

            pairs.Add($"{Encode(fields[i]!.Name!)}={Encode(fields[i]!.Value ?? string.Empty)}");
        }

        return pairs.Count == 0 ? null : string.Join('&', pairs);
    }

    private static string Encode(string value) => Uri.EscapeDataString(value).Replace("%20", "+", StringComparison.Ordinal);
}
