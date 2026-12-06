using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Pingra.Infrastructure.Hosting;

/// <summary>
/// OpenTelemetry for both hosts (C2). Metrics of every "Pingra.*" meter, ASP.NET Core and Npgsql are always collected and scraped
/// by Prometheus on the management port. Traces and an OTLP export exist only with Telemetry:OtlpEndpoint: nothing leaves the
/// process unless an operator asks for it. Outgoing HTTP is not traced at all: those are the targets and webhooks of tenants.
/// </summary>
public static class Telemetry
{
    public const string OtlpEndpointKey = "Telemetry:OtlpEndpoint";

    public static IServiceCollection AddPingraTelemetry(this IServiceCollection services, IConfiguration configuration, string serviceName)
    {
        services.AddMetrics();
        var otlp = configuration.GetValue<Uri?>(OtlpEndpointKey);
        var telemetry = services.AddOpenTelemetry().ConfigureResource(resource => resource.AddService(serviceName));
        telemetry.WithMetrics(metrics =>
        {
            metrics
                .AddMeter("Pingra.*", "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "Npgsql")
                .AddPrometheusExporter(options => options.ScrapeResponseCacheDurationMilliseconds = 0);
            if (otlp is not null)
            {
                metrics.AddOtlpExporter(options => options.Endpoint = otlp);
            }
        });

        if (otlp is not null)
        {
            telemetry.WithTracing(tracing => tracing
                .AddSource(PingraActivity.SourceName)
                .AddAspNetCoreInstrumentation(options =>
                {
                    options.Filter = context => !context.Request.Path.StartsWithSegments("/health", StringComparison.Ordinal);

                    // Query strings can carry anything a client typed: never part of a span.
                    options.EnrichWithHttpRequest = (activity, _) => activity.SetTag("url.query", null);
                })
                .AddNpgsql()
                .AddOtlpExporter(options => options.Endpoint = otlp));
        }

        return services;
    }
}

/// <summary>The spans of Pingra's own work outside requests: a check, a delivery. Tagged with ids only.</summary>
public static class PingraActivity
{
    public const string SourceName = "Pingra";

    public static readonly System.Diagnostics.ActivitySource Source = new(SourceName);
}
