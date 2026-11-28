using Serilog.Events;

namespace Pingra.Api.Diagnostics;

public static class RequestLogLevels
{
    /// <summary>Errors are logged as Error, health probes as Verbose (they are very frequent), the rest as Information.</summary>
    public static LogEventLevel ForRequest(HttpContext context, double elapsedMs, Exception? exception)
    {
        if (exception is not null || context.Response.StatusCode >= 500)
        {
            return LogEventLevel.Error;
        }

        return context.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Verbose : LogEventLevel.Information;
    }
}
