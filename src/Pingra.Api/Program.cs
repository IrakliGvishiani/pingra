using Pingra.Api.Administration;
using Pingra.Api.Alerts;
using Pingra.Api.Analytics;
using Pingra.Api.ApiKeys;
using Pingra.Api.Auth;
using Pingra.Api.Diagnostics;
using Pingra.Infrastructure.Hosting;
using Pingra.Api.Incidents;
using Pingra.Api.Monitors;
using Pingra.Api.Organizations;
using Pingra.Api.RateLimiting;
using Pingra.Api.Requests;
using Pingra.Api.StatusPages;
using Pingra.Application;
using Pingra.Infrastructure;
using Pingra.Infrastructure.Logging;
using Pingra.Infrastructure.Checks;
using Pingra.Infrastructure.Persistence;
using Pingra.Infrastructure.Requests;
using Pingra.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.With<Pingra.Infrastructure.Logging.SecretScrubber>()
    .Enrich.WithProperty("Application", "Pingra.Api")
    .WriteTo.Console(LogFormat.For(builder.Environment, "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {SourceContext}: {Message:lj}{NewLine}{Exception}")));

builder.Services.AddPingraProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new OptionalJsonConverterFactory()));
builder.Services.AddPingraOpenApi();

builder.Services.AddPingraPersistence(builder.Configuration);
builder.Services.AddPingraJwtOptions(builder.Configuration);
builder.Services.AddPingraRedis(builder.Configuration);
builder.Services.AddPingraSecrets(builder.Configuration);
builder.Services.AddPingraCheckOptions(builder.Configuration);
builder.Services.AddPingraAlertStores();
builder.Services.AddPingraApplication();
builder.Services.AddPingraAccounts(builder.Configuration);
builder.Services.AddPingraEmail(builder.Configuration);
builder.Services.AddPingraAuthentication();
builder.Services.AddOrganizationAuthorization();
builder.Services.AddPingraPlatformAdministration();
builder.Services.AddPlatformAdminAuthorization();
builder.Services.AddPingraRateLimiting(builder.Configuration);
builder.Services.AddPingraRequestRunner(builder.Configuration);
builder.Services.AddPingraReverseProxy(builder.Configuration);
builder.Services.AddPingraManagement();
builder.Services.AddPingraTelemetry(builder.Configuration, "pingra-api");
builder.Services.AddHealthChecks().AddPingraReadinessChecks().AddWorkerHeartbeatCheck();

var app = builder.Build();

app.EnsureNoDevelopmentPlaceholders();
app.EnsureSafeOutboundHosts();

app.UsePingraManagementPort();
app.UsePingraReverseProxy();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseSerilogRequestLogging(options => options.GetLevel = RequestLogLevels.ForRequest);
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseMiddleware<RateLimitMiddleware>();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Pingra API v1");
        options.SwaggerEndpoint($"/openapi/{OpenApiSetup.PublicDocument}.json", "Pingra API for programs");
        options.RoutePrefix = "swagger";
    });
}

app.MapPingraHealthEndpoints();

var api = app.MapGroup("/api/v1");
api.MapAuthEndpoints();
api.MapOrganizationEndpoints();
api.MapMonitorEndpoints();
api.MapIncidentEndpoints();
api.MapChannelEndpoints();
api.MapChartEndpoints();
api.MapStatusPageEndpoints();
api.MapApiKeyEndpoints();
api.MapAdminEndpoints();
api.MapRequestEndpoints();

if (app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ApplyMigrationsOnStartup)
{
    // Off by default: deployments run migrations as an explicit step.
    await app.Services.MigratePingraDatabaseAsync();
}

await app.RunAsync();
