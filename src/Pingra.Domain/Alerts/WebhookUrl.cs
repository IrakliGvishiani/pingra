using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Alerts;

/// <summary>
/// Where a webhook is posted to, with the rules of a monitor URL and in addition https. Syntax only: the SSRF guard
/// decides when it is sent.
/// </summary>
public sealed record WebhookUrl
{
    /// <summary>Stands for everything after the host.</summary>
    private const string MaskedPath = "/…";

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

        // Somebody sent back what was shown. It would be a valid URL and replace the real one.
        if (value!.Contains('…'))
        {
            errors.Add(new FieldError(field, ErrorCodes.InvalidValue, "Enter the complete URL."));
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

    /// <summary>Path and query often contain a token, so this is all that is shown of it.</summary>
    public string Mask()
    {
        var parsed = new Uri(Value);
        return $"{parsed.Scheme}://{parsed.Host}{MaskedPath}";
    }

    /// <summary>The form in which it is stored.</summary>
    public ProtectedWebhookUrl Protect(Func<string, ProtectedValue> protect) => ProtectedWebhookUrl.Of(this, protect);

    public override string ToString() => Mask();
}

/// <summary>
/// A webhook URL as a channel keeps it: encrypted, next to the part that may be shown. Both come from the same URL. Only
/// the sender decrypts it.
/// </summary>
public sealed record ProtectedWebhookUrl
{
    private ProtectedWebhookUrl(string masked, ProtectedValue ciphertext)
    {
        Masked = masked;
        Ciphertext = ciphertext;
    }

    public string Masked { get; }

    public ProtectedValue Ciphertext { get; }

    internal static ProtectedWebhookUrl Of(WebhookUrl url, Func<string, ProtectedValue> protect) => new(url.Mask(), protect(url.Value));

    public override string ToString() => Masked;
}
