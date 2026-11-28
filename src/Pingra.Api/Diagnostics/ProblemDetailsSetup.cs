namespace Pingra.Api.Diagnostics;

public static class ProblemDetailsSetup
{
    /// <summary>
    /// RFC 7807 problem details for every error response, with a stable machine-readable "code"
    /// (clients must never depend on the message text) and the request's correlation id.
    /// </summary>
    public static IServiceCollection AddPingraProblemDetails(this IServiceCollection services) =>
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            problem.Extensions.TryAdd("code", ProblemCodes.FromStatus(problem.Status));

            var correlationId = CorrelationIdMiddleware.Get(context.HttpContext);
            if (correlationId is not null)
            {
                problem.Extensions["correlationId"] = correlationId;
            }
        });
}

public static class ProblemCodes
{
    public static string FromStatus(int? status) => status switch
    {
        StatusCodes.Status400BadRequest => "bad_request",
        StatusCodes.Status401Unauthorized => "unauthorized",
        StatusCodes.Status403Forbidden => "forbidden",
        StatusCodes.Status404NotFound => "not_found",
        StatusCodes.Status405MethodNotAllowed => "method_not_allowed",
        StatusCodes.Status409Conflict => "conflict",
        StatusCodes.Status415UnsupportedMediaType => "unsupported_media_type",
        StatusCodes.Status422UnprocessableEntity => "validation_failed",
        StatusCodes.Status429TooManyRequests => "rate_limited",
        StatusCodes.Status503ServiceUnavailable => "service_unavailable",
        >= 500 => "internal_error",
        _ => "error",
    };
}
