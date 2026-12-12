using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Pingra.Domain.Common;

namespace Pingra.Api.Diagnostics;

/// <summary>
/// Maps expected failures to problem details. Everything else falls through to the generic 500 answer, which
/// is logged and contains no internals.
/// </summary>
internal sealed class ApiExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var problem = exception switch
        {
            DomainException domain => FromDomain(domain),
            BadHttpRequestException bad => FromBadRequest(bad),
            _ => null,
        };
        if (problem is null)
        {
            return false;
        }

        httpContext.Response.StatusCode = problem.Status!.Value;
        if (exception is DomainException { Kind: ErrorKind.TooManyRequests } limited
            && limited.Extensions.TryGetValue("retryAfterSeconds", out var seconds))
        {
            httpContext.Response.Headers.RetryAfter = Convert.ToString(seconds, System.Globalization.CultureInfo.InvariantCulture);
        }

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem });
    }

    private static ProblemDetails FromDomain(DomainException exception)
    {
        var problem = new ProblemDetails
        {
            Status = exception.Kind switch
            {
                ErrorKind.Validation => StatusCodes.Status400BadRequest,
                ErrorKind.Unauthorized => StatusCodes.Status401Unauthorized,
                ErrorKind.Forbidden => StatusCodes.Status403Forbidden,
                ErrorKind.NotFound => StatusCodes.Status404NotFound,
                ErrorKind.Conflict => StatusCodes.Status409Conflict,
                ErrorKind.TooManyRequests => StatusCodes.Status429TooManyRequests,
                _ => StatusCodes.Status500InternalServerError,
            },
            Detail = exception.Message,
        };
        foreach (var (name, value) in exception.Extensions)
        {
            problem.Extensions[name] = value;
        }

        problem.Extensions["code"] = exception.Code;
        if (exception.Errors.Count > 0)
        {
            problem.Extensions["errors"] = exception.Errors
                .GroupBy(e => e.Field)
                .ToDictionary(g => g.Key, g => g.Select(e => new FieldProblem(e.Code, e.Message)).ToArray());
        }

        return problem;
    }

    private static ProblemDetails FromBadRequest(BadHttpRequestException exception)
    {
        // The framework message names internal types, so it is not passed on.
        var problem = new ProblemDetails { Status = exception.StatusCode };
        if (exception.StatusCode == StatusCodes.Status400BadRequest)
        {
            problem.Detail = "The request could not be read.";
            problem.Extensions["code"] = "malformed_request";
        }

        return problem;
    }
}

/// <summary>One entry of the "errors" object of a problem.</summary>
public sealed record FieldProblem(string Code, string Message);
