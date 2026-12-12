using System.Net;
using System.Security.Authentication;
using Pingra.Domain.Checks;

namespace Pingra.Infrastructure.Checks;

/// <summary>
/// The HTTP client for everything that customers can point somewhere: checks, webhooks and the request runner. Connections are opened by the
/// guard only. It never follows redirects, and it validates certificates.
/// </summary>
internal static class GuardedHttp
{
    public const int MaxHeadersKilobytes = 32;
    private static readonly TimeSpan _connectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _connectionLifetime = TimeSpan.FromSeconds(30);

    public static HttpMessageInvoker Create(GuardedConnector connector, DecompressionMethods decompression, TimeSpan? connectTimeout = null) =>
        new(new SocketsHttpHandler
    {
        ConnectCallback = connector.ConnectAsync,
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = decompression,
        ConnectTimeout = connectTimeout ?? _connectTimeout,
        PooledConnectionLifetime = _connectionLifetime,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(5),
        MaxResponseHeadersLength = MaxHeadersKilobytes,
        MaxResponseDrainSize = 0, // the rest of a body is never read, the connection is closed instead
        ActivityHeadersPropagator = null, // our trace ids are nobody else's business
    });

    /// <summary>What an exception of the client means. Cancellation by the caller is not meant here.</summary>
    public static bool IsFailure(Exception e) => e is OperationCanceledException or HttpRequestException or IOException or InvalidDataException;

    /// <summary>Texts of our own. Messages of exceptions can contain addresses and parts of what was sent.</summary>
    public static CheckFailure Describe(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case ConnectRefusedException refused:
                    return new CheckFailure(refused.Type, refused.Message);
                case AuthenticationException:
                case HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }:
                    return new CheckFailure(CheckErrorType.Tls, "The secure connection cannot be established (certificate or protocol).");
                case InvalidDataException:
                    return new CheckFailure(CheckErrorType.BodyMismatch, "The response body cannot be decompressed.");
                case OperationCanceledException:
                    return new CheckFailure(CheckErrorType.Connect, "The connection cannot be established in time.");
                case HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded }:
                    return new CheckFailure(CheckErrorType.Connect, "The response headers are too large.");
            }
        }

        return new CheckFailure(CheckErrorType.Connect, "The connection failed or the answer is not valid HTTP.");
    }
}
