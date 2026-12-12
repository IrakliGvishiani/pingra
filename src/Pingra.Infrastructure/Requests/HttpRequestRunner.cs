using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Unicode;
using Microsoft.Extensions.Options;
using Pingra.Application.Checks;
using Pingra.Application.Requests;
using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;
using Pingra.Domain.Requests;
using Pingra.Infrastructure.Checks;

namespace Pingra.Infrastructure.Requests;

/// <summary>
/// Sends a request of the runner with the client and the SSRF guard of the check engine (<see cref="GuardedHttp"/>,
/// <see cref="GuardedConnector"/>): one DNS answer per connection, every address checked when the connection is opened, blocked
/// ranges and ports, no proxy, no cookies. Redirects are followed here, up to a limit, and every hop passes the same URL rules and the
/// guard again; credentials and the body never follow to another origin. At most the limit of decompressed bytes is read.
/// </summary>
internal sealed class HttpRequestRunner : IRequestRunner, IDisposable
{
    private const int ChunkBytes = 16 * 1024;

    // Shown as text. Everything else, and anything that does not look like UTF-8 text without a type, is described instead.
    private static readonly string[] _textTypes =
    [
        "application/json", "application/xml", "application/javascript", "application/x-www-form-urlencoded", "application/graphql",
        "application/x-ndjson", "application/yaml", "application/x-yaml",
    ];

    private readonly HttpMessageInvoker _http;
    private readonly OutboundTargetPolicy _policy;
    private readonly RequestRunnerOptions _options;
    private readonly TimeProvider _time;

    public HttpRequestRunner(GuardedConnector connector, OutboundTargetPolicy policy, IOptions<RequestRunnerOptions> options, TimeProvider time)
    {
        _policy = policy;
        _options = options.Value;
        _time = time;
        _http = GuardedHttp.Create(connector, DecompressionMethods.All, _options.ConnectTimeout);
    }

    public void Dispose() => _http.Dispose();

    public async Task<RunResult> RunAsync(OutboundRequest request, CancellationToken ct)
    {
        var started = _time.GetTimestamp();
        var hops = new List<RunHop>();
        using var timeout = new CancellationTokenSource(_options.Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            return await SendAsync(request, hops, started, linked.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && GuardedHttp.IsFailure(e))
        {
            var (code, message) = timeout.IsCancellationRequested
                ? (RunErrorCodes.Timeout, $"No complete answer within {_options.Timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s.")
                : Describe(e);
            return RunResult.Failed(code, message, Elapsed(started), hops);
        }
    }

    private async Task<RunResult> SendAsync(OutboundRequest request, List<RunHop> hops, long started, CancellationToken ct)
    {
        while (true)
        {
            var uri = new Uri(request.Url.Value);
            if (!_policy.AllowsPort(uri.IdnHost, uri.Port))
            {
                return RunResult.Failed(RunErrorCodes.BlockedPort, "This port is not allowed: it belongs to a service that is not HTTP.", Elapsed(started), hops);
            }

            using var message = CreateMessage(request);
            using var response = await _http.SendAsync(message, ct);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308 && FindLocation(response, uri) is { } location)
            {
                hops.Add(new RunHop(status, location.AbsoluteUri));
                if (hops.Count > _options.MaxRedirects)
                {
                    return RunResult.Failed(RunErrorCodes.TooManyRedirects, $"More than {_options.MaxRedirects} redirects.", Elapsed(started), hops);
                }

                // The same rules as for the first URL: http or https, no credentials. The guard decides about the address.
                if (MonitorUrl.Parse(location.AbsoluteUri, "url", []) is not { } target)
                {
                    return RunResult.Failed(RunErrorCodes.RedirectBlocked, "The target of the redirect is not allowed: only http and https without credentials.", Elapsed(started), hops);
                }

                if (request.WouldTakeBodyTo(target, status))
                {
                    return RunResult.Failed(RunErrorCodes.RedirectBlocked, "The redirect would send the request body to another server.", Elapsed(started), hops);
                }

                request = request.RedirectedTo(target, status);
                continue;
            }

            var headersMs = Elapsed(started);
            var (headers, headersTruncated) = ReadHeaders(response);
            var contentType = response.Content.Headers.ContentType;
            var (body, size, truncated, notShown) = request.Method is RequestMethod.HEAD
                ? (null, 0, false, BodyNotShownReasons.Empty)
                : await ReadBodyAsync(response, contentType, ct);
            var total = Elapsed(started);
            return new RunResult
            {
                StatusCode = status,
                Reason = response.ReasonPhrase,
                Timings = new RunTimings(total, headersMs, total - headersMs),
                Size = size,
                Truncated = truncated,
                Redirects = hops,
                Headers = headers,
                HeadersTruncated = headersTruncated,
                ContentType = contentType?.ToString(),
                Body = body,
                BodyNotShown = notShown,
            };
        }
    }

    private static HttpRequestMessage CreateMessage(OutboundRequest request)
    {
        var message = new HttpRequestMessage(new HttpMethod(request.Method.ToString()), request.Url.Value);
        if (request.Body is not null)
        {
            message.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(request.Body));
        }

        foreach (var header in request.Headers)
        {
            // Content headers belong to the content. Without one they describe nothing and are not sent.
            if (!message.Headers.TryAddWithoutValidation(header.Name, header.Value))
            {
                message.Content?.Headers.TryAddWithoutValidation(header.Name, header.Value);
            }
        }

        if (message.Content is { } content && content.Headers.ContentType is null && RequestToMonitor.ContentType(request.BodyType) is { } type)
        {
            content.Headers.TryAddWithoutValidation("Content-Type", type);
        }

        if (!request.Headers.Any(h => h.Name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
        {
            message.Headers.TryAddWithoutValidation("User-Agent", HttpCheckExecutor.UserAgent);
        }

        return message;
    }

    private static Uri? FindLocation(HttpResponseMessage response, Uri current) =>
        response.Headers.NonValidated.TryGetValues("Location", out var values) && values.Count == 1
            && Uri.TryCreate(current, values.ToString(), out var location)
            ? location
            : null;

    /// <summary>As the other side sent them, each value on its own; at most the configured number.</summary>
    private (IReadOnlyList<ResponseHeaderDto> Headers, bool Truncated) ReadHeaders(HttpResponseMessage response)
    {
        var all = response.Headers.NonValidated.Concat(response.Content.Headers.NonValidated)
            .SelectMany(h => h.Value.Select(v => new ResponseHeaderDto(h.Key, v)));
        var headers = all.Take(_options.MaxResponseHeaders + 1).ToList();
        return headers.Count > _options.MaxResponseHeaders ? (headers[.._options.MaxResponseHeaders], true) : (headers, false);
    }

    /// <summary>
    /// Reads at most the limit of decompressed bytes, plus at most one chunk to tell whether there was more. Nothing beyond is read:
    /// the connection is closed instead (<c>MaxResponseDrainSize = 0</c>).
    /// </summary>
    private async Task<(string? Body, long Size, bool Truncated, string? NotShown)> ReadBodyAsync(
        HttpResponseMessage response, MediaTypeHeaderValue? contentType, CancellationToken ct)
    {
        var limit = _options.MaxResponseBytes;
        using var kept = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        var total = 0L;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            while (total <= limit)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(0, ChunkBytes), ct);
                if (read == 0)
                {
                    break;
                }

                kept.Write(chunk, 0, (int)Math.Min(read, Math.Max(0, limit - total)));
                total += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        var truncated = total > limit;
        var bytes = kept.GetBuffer().AsSpan(0, (int)kept.Length);
        if (bytes.Length == 0)
        {
            return (null, 0, truncated, BodyNotShownReasons.Empty);
        }

        if (!IsText(contentType?.MediaType, bytes))
        {
            return (null, bytes.Length, truncated, BodyNotShownReasons.Binary);
        }

        return (Decode(contentType?.CharSet, bytes), bytes.Length, truncated, null);
    }

    private static bool IsText(string? mediaType, ReadOnlySpan<byte> bytes)
    {
        if (mediaType is null)
        {
            // No type: text when it has no NUL and is valid UTF-8 (a cut-off last character is allowed).
            return !bytes.Contains((byte)0) && Utf8.IsValid(bytes[..Math.Max(0, bytes.Length - 3)]);
        }

        var type = mediaType.ToLowerInvariant();
        return type.StartsWith("text/", StringComparison.Ordinal) || _textTypes.Contains(type)
            || type.EndsWith("+json", StringComparison.Ordinal) || type.EndsWith("+xml", StringComparison.Ordinal);
    }

    private static string Decode(string? charset, ReadOnlySpan<byte> bytes)
    {
        var encoding = Encoding.UTF8;
        if (charset is not null)
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim('"'));
            }
            catch (ArgumentException)
            {
                // Unknown charset: UTF-8, with replacement characters where it does not fit.
            }
        }

        return encoding.GetString(bytes);
    }

    /// <summary>Texts of our own. Messages of exceptions can contain addresses and parts of what was sent.</summary>
    private (string Code, string Message) Describe(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case ConnectRefusedException { Type: CheckErrorType.Blocked }:
                    return (RunErrorCodes.BlockedAddress, "The target address is not allowed: it is not a public address.");
                case ConnectRefusedException { Type: CheckErrorType.Dns }:
                    return (RunErrorCodes.DnsFailed, "The host name cannot be resolved.");
                case ConnectRefusedException:
                    return (RunErrorCodes.ConnectionRefused, "The connection was refused or the host cannot be reached.");
                case AuthenticationException:
                case HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }:
                    return (RunErrorCodes.TlsError, "The secure connection cannot be established (certificate or protocol).");
                case InvalidDataException:
                    return (RunErrorCodes.DecompressionFailed, "The response body cannot be decompressed.");
                case HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded }:
                    return (RunErrorCodes.ResponseTooLarge, $"The response headers are larger than {GuardedHttp.MaxHeadersKilobytes} KB.");
                case OperationCanceledException:
                    return (RunErrorCodes.Timeout, $"The connection cannot be established within {_options.ConnectTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s.");
            }
        }

        return (RunErrorCodes.ConnectionFailed, "The connection failed or the answer is not valid HTTP.");
    }

    private int Elapsed(long started) => (int)_time.GetElapsedTime(started).TotalMilliseconds;
}
