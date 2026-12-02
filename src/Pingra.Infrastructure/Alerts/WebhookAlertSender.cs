using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using Pingra.Application.Alerts;
using Pingra.Application.Checks;
using Pingra.Application.Security;
using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;
using Pingra.Domain.Common;
using Pingra.Infrastructure.Checks;

namespace Pingra.Infrastructure.Alerts;

/// <summary>
/// Posts the payload with a signature. Uses the guarded client of the checks, because whoever manages channels decides
/// where it goes. The response body is never read. This is the only place where the URL is decrypted.
/// </summary>
internal sealed class WebhookAlertSender(
    GuardedConnector connector, OutboundTargetPolicy policy, ISecretProtector protector, IOptions<AlertOptions> options, TimeProvider time)
    : IAlertSender, IDisposable
{
    public const string UserAgent = "Pingra-Webhook/1.0";

    private readonly HttpMessageInvoker _http = GuardedHttp.Create(connector, DecompressionMethods.None);

    public ChannelType Channel => ChannelType.Webhook;

    public void Dispose() => _http.Dispose();

    public async Task<SendResult> SendAsync(OutgoingAlert alert, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var message = new HttpRequestMessage();
        try
        {
            if (Prepare(message, alert) is { } reason)
            {
                return SendResult.Rejected(reason);
            }
        }
        catch (SecretUnreadableException)
        {
            return SendResult.Rejected(SendReasons.SecretUnreadable); // a lost key does not come back by itself
        }

        using var timeout = new CancellationTokenSource(options.Value.WebhookTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            using var response = await _http.SendAsync(message, linked.Token); // ends with the headers
            return Judge((int)response.StatusCode, response.Headers.RetryAfter);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && GuardedHttp.IsFailure(e))
        {
            return timeout.IsCancellationRequested ? SendResult.Failed(SendReasons.Timeout) : Judge(GuardedHttp.Describe(e).Type);
        }
        catch (Exception e) when (ct.IsCancellationRequested && e is not OperationCanceledException)
        {
            throw new OperationCanceledException(ct);
        }
    }

    /// <summary>Why the URL cannot be used (any more), otherwise null. What is open for the demo can change.</summary>
    private string? Prepare(HttpRequestMessage message, OutgoingAlert alert)
    {
        var (encryptedUrl, encryptedSecret) = (alert.Recipient.Url, alert.Recipient.SigningSecret);
        if (encryptedUrl is null || encryptedSecret is null)
        {
            throw new ArgumentException("A webhook needs a URL and a secret.", nameof(alert));
        }

        var errors = new List<FieldError>();
        if (WebhookUrl.Parse(protector.Unprotect(encryptedUrl), "target", policy.IsAllowedPrivateHost, errors) is not { } url)
        {
            return errors.Any(e => e.Code == ErrorCodes.SchemeNotAllowed) ? SendReasons.Blocked : SendReasons.UrlInvalid;
        }

        var body = Encoding.UTF8.GetBytes(alert.Payload);
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        message.Method = HttpMethod.Post;
        message.RequestUri = new Uri(url.Value);
        message.Content = new ByteArrayContent(body);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        message.Headers.TryAddWithoutValidation("X-Pingra-Event", alert.Event.ToString());
        message.Headers.TryAddWithoutValidation("X-Pingra-Delivery", alert.DeliveryId.ToString());
        message.Headers.TryAddWithoutValidation("X-Pingra-Timestamp", now.ToString(CultureInfo.InvariantCulture));
        message.Headers.TryAddWithoutValidation("X-Pingra-Signature", WebhookSignature.Create(protector.Unprotect(encryptedSecret), now, body));
        return null;
    }

    /// <summary>
    /// Only what can change is tried again. 401 and 403 are a configuration of the receiver, which can be fixed, for example
    /// while the secret is rotated.
    /// </summary>
    private SendResult Judge(int status, RetryConditionHeaderValue? retryAfter) => status switch
    {
        >= 200 and <= 299 => SendResult.Sent,
        >= 300 and <= 399 => SendResult.Rejected(SendReasons.RedirectNotFollowed),
        401 or 403 or 408 or 425 or 429 or >= 500 => SendResult.Failed(
            SendReasons.Status(status), retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - time.GetUtcNow() : null)),
        _ => SendResult.Rejected(SendReasons.Status(status)),
    };

    private static SendResult Judge(CheckErrorType type) => type switch
    {
        CheckErrorType.Blocked => SendResult.Rejected(SendReasons.Blocked),
        CheckErrorType.Dns => SendResult.Failed(SendReasons.DnsFailed),
        CheckErrorType.Tls => SendResult.Failed(SendReasons.TlsFailed),
        _ => SendResult.Failed(SendReasons.ConnectFailed),
    };
}
