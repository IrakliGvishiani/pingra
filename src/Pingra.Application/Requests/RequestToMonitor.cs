using Pingra.Application.Monitors;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Requests;

namespace Pingra.Application.Requests;

/// <summary>A part of a request that the monitor does not get, and why. Part: "query:name", "header:name" or "body".</summary>
public sealed record NotConverted(string Part, string Reason);

/// <summary>The input for <see cref="CreateMonitor"/>, which applies every rule of monitors (plan, URL, headers, secrets).</summary>
public sealed record MonitorConversion(CreateMonitorInput Input, IReadOnlyList<NotConverted> NotConverted)
{
    public override string ToString() => nameof(MonitorConversion);
}

/// <summary>
/// Converts a request into a monitor. Monitors know GET, HEAD and POST; other methods cannot be converted at all. Headers that stay
/// with their origin become secret headers of the monitor. From the history, secret values were never stored (ADR 0023): such
/// headers, query parameters and bodies are left out and named, so the member can add them to the monitor.
/// </summary>
public static class RequestToMonitor
{
    private const string NotStored = "The value is a secret and was not stored in the history. Add it to the monitor.";

    public static MonitorConversion From(OutboundRequest request, string? name, int? intervalSeconds)
    {
        var method = MonitorMethod(request.Method);
        var headers = request.Headers.Select(h => new MonitorHeaderInput(h.Name, h.Value, h.StaysWithOrigin)).ToList();
        return Build(method, request.Url.Value, headers, request.BodyType, request.Body, name, intervalSeconds, []);
    }

    public static MonitorConversion From(RequestRun run, string? name, int? intervalSeconds)
    {
        var method = MonitorMethod(run.Method);
        var notConverted = new List<NotConverted>();
        var url = WithoutRedactedQuery(run.Url, notConverted);
        var headers = new List<MonitorHeaderInput>();
        foreach (var header in run.Headers)
        {
            if (header.Value is null)
            {
                notConverted.Add(new NotConverted($"header:{header.Name}", NotStored));
            }
            else
            {
                headers.Add(new MonitorHeaderInput(header.Name, header.Value, SecretNames.IsSecretLike(header.Name)));
            }
        }

        var body = run.Body;
        if (run.BodyOmitted || (body is not null && body.Contains(RequestRun.Redacted, StringComparison.Ordinal)))
        {
            notConverted.Add(new NotConverted(
                "body",
                run.BodyOmitted ? "The body was larger than the history keeps." : "The body has secret values that were not stored."));
            body = null;
        }

        return Build(method, url, headers, body is null ? RequestBodyType.None : run.BodyType, body, name, intervalSeconds, notConverted);
    }

    private static MonitorConversion Build(
        string method,
        string url,
        List<MonitorHeaderInput> headers,
        RequestBodyType bodyType,
        string? body,
        string? name,
        int? intervalSeconds,
        List<NotConverted> notConverted)
    {
        if (body is not null && method != nameof(Domain.Monitors.MonitorMethod.POST))
        {
            notConverted.Add(new NotConverted("body", $"Monitors send a body only with POST."));
            body = null;
        }

        if (body is not null && ContentType(bodyType) is { } type && !headers.Exists(h => string.Equals(h.Name, "Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            headers.Add(new MonitorHeaderInput("Content-Type", type, false));
        }

        var input = new CreateMonitorInput(name, url, method, [.. headers], body, IntervalSeconds: intervalSeconds);
        return new MonitorConversion(input, notConverted);
    }

    /// <summary>The same defaults as the runner sends.</summary>
    public static string? ContentType(RequestBodyType type) => type switch
    {
        RequestBodyType.Json => "application/json",
        RequestBodyType.Text => "text/plain; charset=utf-8",
        RequestBodyType.Form => "application/x-www-form-urlencoded",
        _ => null,
    };

    private static string MonitorMethod(RequestMethod method) => method switch
    {
        RequestMethod.GET => nameof(Domain.Monitors.MonitorMethod.GET),
        RequestMethod.HEAD => nameof(Domain.Monitors.MonitorMethod.HEAD),
        RequestMethod.POST => nameof(Domain.Monitors.MonitorMethod.POST),
        _ => throw DomainException.Invalid(new FieldError(
            "method", ErrorCodes.NotSupportedByMonitors, $"Monitors use GET, HEAD or POST; a {method} request cannot become a monitor.")),
    };

    private static string WithoutRedactedQuery(string url, List<NotConverted> notConverted)
    {
        var start = url.IndexOf('?', StringComparison.Ordinal);
        if (start < 0)
        {
            return url;
        }

        var kept = new List<string>();
        foreach (var pair in url[(start + 1)..].Split('&'))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var pairName = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
            if (equals >= 0 && RequestRun.IsRedacted(pairName, pair[(equals + 1)..]))
            {
                notConverted.Add(new NotConverted($"query:{pairName}", NotStored));
            }
            else
            {
                kept.Add(pair);
            }
        }

        return kept.Count == 0 ? url[..start] : $"{url[..start]}?{string.Join('&', kept)}";
    }
}
