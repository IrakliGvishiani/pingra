using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;

namespace Pingra.Application.Checks;

/// <summary>A header as it is sent, with the plain value. Only exists while a check runs.</summary>
public sealed record CheckHeader(string Name, string Value, bool IsSecret)
{
    private static readonly string[] _credentials = ["Authorization", "Cookie", "Proxy-Authorization"];

    /// <summary>Must never reach another origin than the one it was entered for.</summary>
    public bool StaysWithOrigin => IsSecret || _credentials.Contains(Name, StringComparer.OrdinalIgnoreCase);

    public override string ToString() => Name;
}

/// <summary>One request of a check, the first one or one after a redirect.</summary>
public sealed record CheckRequest(
    MonitorUrl Url,
    MonitorMethod Method,
    IReadOnlyList<CheckHeader> Headers,
    string? Body,
    CheckExpectations Expectations,
    TimeSpan Timeout)
{
    /// <summary>The status that answers the check is never followed, also when it is a redirect.</summary>
    public bool Follows(int status) => status is 301 or 302 or 303 or 307 or 308 && !Expectations.Status.Matches(status);

    /// <summary>307 and 308 would send the body again. Another origin never gets it, so such a redirect is not followed.</summary>
    public bool WouldTakeBodyTo(MonitorUrl target, int status) =>
        !string.IsNullOrEmpty(Body) && status is (307 or 308) && !Url.HasSameOrigin(target);

    /// <summary>
    /// The request after a redirect. Credentials that were dropped for another origin do not come back, also when the
    /// chain returns to the first origin.
    /// </summary>
    public CheckRequest RedirectedTo(MonitorUrl target, int status)
    {
        var becomesGet = Method is MonitorMethod.POST && status is 301 or 302 or 303;
        var sameOrigin = Url.HasSameOrigin(target);
        return this with
        {
            Url = target,
            Method = becomesGet ? MonitorMethod.GET : Method,
            Body = becomesGet || !sameOrigin ? null : Body,
            Headers = sameOrigin ? Headers : [.. Headers.Where(h => !h.StaysWithOrigin)],
        };
    }

    /// <summary>URL, headers and body may contain credentials.</summary>
    public override string ToString() => nameof(CheckRequest);
}
