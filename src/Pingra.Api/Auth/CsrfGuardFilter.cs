using Pingra.Domain.Common;

namespace Pingra.Api.Auth;

/// <summary>
/// For endpoints authenticated by the cookie alone. A custom header and a JSON content type cannot be sent by a
/// cross-site form; a cross-site fetch needs a CORS preflight, which this API never grants.
/// </summary>
internal sealed class CsrfGuardFilter : IEndpointFilter
{
    public const string HeaderName = "X-Pingra-Client";
    public const string HeaderValue = "web";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        if (!request.HasJsonContentType())
        {
            return Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, detail: "Send Content-Type: application/json.");
        }

        if (request.Headers[HeaderName] != HeaderValue)
        {
            throw new DomainException(
                ErrorKind.Validation, ErrorCodes.ClientHeaderRequired, $"Send the header {HeaderName}: {HeaderValue}.");
        }

        return await next(context);
    }
}
