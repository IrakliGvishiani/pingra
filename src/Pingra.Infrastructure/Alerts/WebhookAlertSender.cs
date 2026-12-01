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
            if (!Prepare(message, alert))
            {
                return SendResult.Failed(SendReasons.Blocked);
            }
        }
        catch (SecretUnreadableException)
        {
            return SendResult.Failed(SendReasons.SecretUnreadable); // the key may come back
        }

        using var timeout = new CancellationTokenSource(options.Value.WebhookTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            using var response = await _http.SendAsync(message, linked.Token); // ends with the headers
            return Judge((int)response.StatusCode);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && GuardedHttp.IsFailure(e))
        {
            return SendResult.Failed(timeout.IsCancellationRequested ? SendReasons.Timeout : Reason(GuardedHttp.Describe(e).Type));
        }
        catch (Exception e) when (ct.IsCancellationRequested && e is not OperationCanceledException)
        {
            throw new OperationCanceledException(ct);
        }
    }

    /// <summary>False when the URL is not allowed (any more): what is open for the demo can change.</summary>
    private bool Prepare(HttpRequestMessage message, OutgoingAlert alert)
    {
        var (encryptedUrl, encryptedSecret) = (alert.Recipient.Url, alert.Recipient.SigningSecret);
        if (encryptedUrl is null || encryptedSecret is null)
        {
            throw new ArgumentException("A webhook needs a URL and a secret.", nameof(alert));
        }

        if (WebhookUrl.Parse(protector.Unprotect(encryptedUrl), "target", policy.IsAllowedPrivateHost, []) is not { } url)
        {
            return false;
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
        return true;
    }

    private static SendResult Judge(int status) => status switch
    {
        >= 200 and <= 299 => SendResult.Sent,
        >= 300 and <= 399 => SendResult.Failed(SendReasons.RedirectNotFollowed),
        _ => SendResult.Failed(SendReasons.Status(status)),
    };

    private static string Reason(CheckErrorType type) => type switch
    {
        CheckErrorType.Blocked => SendReasons.Blocked,
        CheckErrorType.Dns => SendReasons.DnsFailed,
        CheckErrorType.Tls => SendReasons.TlsFailed,
        _ => SendReasons.ConnectFailed,
    };
}
