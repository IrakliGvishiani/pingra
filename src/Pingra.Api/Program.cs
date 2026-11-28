using Pingra.Api.Diagnostics;
using Pingra.Api.Health;
using Pingra.Infrastructure;
using Pingra.Infrastructure.Persistence;
using Pingra.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "Pingra.Api"));

builder.Services.AddPingraProblemDetails();
builder.Services.AddOpenApi();

builder.Services.AddPingraPersistence(builder.Configuration);
builder.Services.AddPingraJwtOptions(builder.Configuration);
builder.Services.AddPingraRedis(builder.Configuration);
builder.Services.AddHealthChecks().AddPingraReadinessChecks();

var app = builder.Build();

app.EnsureNoDevelopmentPlaceholders();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging(options => options.GetLevel = RequestLogLevels.ForRequest);
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Pingra API v1");
        options.RoutePrefix = "swagger";
    });
}

app.MapPingraHealthEndpoints();

if (app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ApplyMigrationsOnStartup)
{
    // Off by default: deployments run migrations as an explicit step.
    await app.Services.MigratePingraDatabaseAsync();
}

await app.RunAsync();
