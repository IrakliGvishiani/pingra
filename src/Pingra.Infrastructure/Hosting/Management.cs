using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Pingra.Infrastructure.Hosting;

/// <summary>
/// The port for operators (C1, C2): health details and metrics. Off unless set; never published to the internet. Kestrel must
/// listen on it as well (ASPNETCORE_HTTP_PORTS="8080;8081" for the API; the Worker listens on it alone).
/// </summary>
public sealed class ManagementOptions
{
    public const string SectionName = "Management";

    [Range(1, 65535)]
    public int? Port { get; set; }
}

public static class Management
{
    public static IServiceCollection AddPingraManagement(this IServiceCollection services)
    {
        services.AddOptions<ManagementOptions>().BindConfiguration(ManagementOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        return services;
    }

    /// <summary>Public: the process is up. Says nothing but the status.</summary>
    public static HealthCheckOptions Live() => new() { Predicate = _ => false, ResponseWriter = WriteStatusAsync };

    /// <summary>Public: the dependencies are reachable. Says nothing but the status; 503 when unhealthy, 200 when degraded.</summary>
    public static HealthCheckOptions Ready() => new() { Predicate = IsReadiness, ResponseWriter = WriteStatusAsync };

    /// <summary>The public health endpoints of a host with routing (the API).</summary>
    public static IEndpointRouteBuilder MapPingraHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", Live());
        endpoints.MapHealthChecks("/health/ready", Ready());
        return endpoints;
    }

    /// <summary>
    /// Requests that arrive on the management port get a pipeline of their own, before anything else: health details, metrics
    /// (/metrics), then whatever <paramref name="configure"/> adds, then 404. Plain middleware, no routing: endpoints mapped in a branch would land
    /// in the routes of the public pipeline as well. Nothing of the public API is reachable on this port.
    /// </summary>
    public static IApplicationBuilder UsePingraManagementPort(this IApplicationBuilder app, Action<IApplicationBuilder>? configure = null)
    {
        if (app.ApplicationServices.GetRequiredService<IOptions<ManagementOptions>>().Value.Port is not { } port)
        {
            return app;
        }

        return app.MapWhen(context => context.Connection.LocalPort == port, branch =>
        {
            branch.UseHealthChecks("/health/details", new HealthCheckOptions { Predicate = IsReadiness, ResponseWriter = WriteDetailsAsync });
            branch.UseOpenTelemetryPrometheusScrapingEndpoint();
            configure?.Invoke(branch);
            branch.Run(context =>
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            });
        });
    }

    private static bool IsReadiness(HealthCheckRegistration registration) => registration.Tags.Contains(DependencyInjection.ReadyTag);

    private static Task WriteStatusAsync(HttpContext context, HealthReport report)
    {
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(new { status = report.Status.ToString() }, context.RequestAborted);
    }

    /// <summary>Descriptions are fixed texts and data are numbers: no exception, message or connection string.</summary>
    private static Task WriteDetailsAsync(HttpContext context, HealthReport report)
    {
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(
            new
            {
                status = report.Status.ToString(),
                totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
                checks = report.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    description = e.Value.Description,
                    durationMs = Math.Round(e.Value.Duration.TotalMilliseconds, 1),
                    data = e.Value.Data,
                }),
            },
            context.RequestAborted);
    }
}
