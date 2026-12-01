using System.Net;
using System.Text;
using Pingra.Application.Checks;
using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;

namespace Pingra.Infrastructure.Checks;

/// <summary>
/// Sends the request of a check. Redirects are followed here and not by the handler, so that every hop passes the guard
/// and credentials can be removed.
/// </summary>
internal sealed class HttpCheckExecutor : ICheckExecutor, IDisposable
{
    public const int MaxRedirects = 5;
    public const int MaxBodyBytes = 64 * 1024;
    public const string UserAgent = "Pingra/1.0";

    private readonly HttpMessageInvoker _http;
    private readonly TimeProvider _time;

    public HttpCheckExecutor(GuardedConnector connector, TimeProvider time)
    {
        _time = time;
        _http = GuardedHttp.Create(connector, DecompressionMethods.All);
    }

    public void Dispose() => _http.Dispose();

    public async Task<CheckExchange> ExecuteAsync(CheckRequest request, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(request.Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            return await SendAsync(request, linked.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && GuardedHttp.IsFailure(e))
        {
            return timeout.IsCancellationRequested
                ? CheckExchange.Failed(CheckErrorType.Timeout, $"No complete answer within {request.Timeout.TotalSeconds:0.###} s.")
                : CheckExchange.Failed(GuardedHttp.Describe(e));
        }
    }

    private async Task<CheckExchange> SendAsync(CheckRequest request, CancellationToken ct)
    {
        var started = _time.GetTimestamp();
        for (var hop = 0; ; hop++)
        {
            using var message = CreateMessage(request);
            using var response = await _http.SendAsync(message, ct);
            var status = (int)response.StatusCode;
            if (!request.Follows(status) || FindLocation(response, message.RequestUri!) is not { } location)
            {
                var elapsed = (int)_time.GetElapsedTime(started).TotalMilliseconds;
                return CheckExchange.Answered(new CheckObservation(status, elapsed, await ReadBodyAsync(request, response, ct)));
            }

            if (hop == MaxRedirects)
            {
                return CheckExchange.Failed(CheckErrorType.TooManyRedirects, $"More than {MaxRedirects} redirects.");
            }

            // The same rules as for a monitor: http or https, no credentials.
            if (MonitorUrl.Parse(location.AbsoluteUri, "url", []) is not { } target)
            {
                return CheckExchange.Failed(CheckErrorType.Blocked, "The target of the redirect is not allowed.");
            }

            if (request.WouldTakeBodyTo(target, status))
            {
                return CheckExchange.Failed(CheckErrorType.Blocked, "The redirect would send the request body to another server.");
            }

            request = request.RedirectedTo(target, status);
        }
    }

    private static HttpRequestMessage CreateMessage(CheckRequest request)
    {
        var message = new HttpRequestMessage(new HttpMethod(request.Method.ToString()), request.Url.Value);
        if (request.Method is MonitorMethod.POST)
        {
            message.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(request.Body ?? string.Empty));
        }

        foreach (var header in request.Headers)
        {
            // Content headers belong to the content. Without one (GET, HEAD) they describe nothing and are not sent.
            if (!message.Headers.TryAddWithoutValidation(header.Name, header.Value))
            {
                message.Content?.Headers.TryAddWithoutValidation(header.Name, header.Value);
            }
        }

        if (!request.Headers.Any(h => h.Name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
        {
            message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        }

        return message;
    }

    private static Uri? FindLocation(HttpResponseMessage response, Uri current) =>
        response.Headers.NonValidated.TryGetValues("Location", out var values) && values.Count == 1
            && Uri.TryCreate(current, values.ToString(), out var location)
            ? location
            : null;

    /// <summary>At most the limit of decompressed bytes is read, however much the other side sends.</summary>
    private static async Task<string?> ReadBodyAsync(CheckRequest request, HttpResponseMessage response, CancellationToken ct)
    {
        if (request.Expectations.TextToFind is null || request.Method is MonitorMethod.HEAD)
        {
            return null;
        }

        var buffer = new byte[MaxBodyBytes];
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return Encoding.UTF8.GetString(buffer, 0, length);
    }
}
