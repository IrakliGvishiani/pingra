using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Alerts;

/// <summary>
/// Where a webhook is posted to, with the rules of a monitor URL and in addition https. Syntax only: the SSRF guard
/// decides when it is sent.
/// </summary>
public sealed record WebhookUrl
{
    private WebhookUrl(string value) => Value = value;

    public string Value { get; }

    /// <summary>
    /// Null when the input is invalid; the reason is added to <paramref name="errors"/>. Plain http is for the hosts that
    /// the configuration opens for the demo.
    /// </summary>
    public static WebhookUrl? Parse(string? value, string field, Func<string, bool> mayUseHttp, List<FieldError> errors)
    {
        if (MonitorUrl.Parse(value, field, errors) is not { } url)
        {
            return null;
        }

        var parsed = new Uri(url.Value);
        if (parsed.Scheme != Uri.UriSchemeHttps && !mayUseHttp(parsed.IdnHost))
        {
            errors.Add(new FieldError(field, ErrorCodes.SchemeNotAllowed, "Webhooks need https."));
            return null;
        }

        return new WebhookUrl(url.Value);
    }

    /// <summary>For values that were validated when they were saved. Rules may become stricter later.</summary>
    public static WebhookUrl FromStorage(string value) => new(value);

    /// <summary>Path and query often contain a token.</summary>
    public string Mask()
    {
        var parsed = new Uri(Value);
        return $"{parsed.Scheme}://{parsed.Host}";
    }

    public override string ToString() => Mask();
}
