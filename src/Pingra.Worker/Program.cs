using Pingra.Infrastructure;
using Pingra.Infrastructure.Logging;
using Pingra.Infrastructure.Alerts;
using Pingra.Infrastructure.Checks;
using Pingra.Infrastructure.Hosting;
using Pingra.Infrastructure.Redis;
using Pingra.Infrastructure.Security;
using Pingra.Worker;
using Serilog;

// A web host only for its management port (health, metrics); the work is done by the hosted services.
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPingraWorker(builder.Configuration);
builder.Services.AddPingraSecrets(builder.Configuration);
builder.Services.AddPingraPersistence(builder.Configuration);
builder.Services.AddPingraRedis(builder.Configuration);
builder.Services.AddPingraStatusPageSignals();
builder.Services.AddPingraChecks(builder.Configuration);
builder.Services.AddPingraCheckStores();
builder.Services.AddPingraAlertStores();
builder.Services.AddPingraAlertSending(builder.Configuration);
builder.Services.AddPingraAnalytics();
builder.Services.AddPingraManagement();
builder.Services.AddPingraTelemetry(builder.Configuration, "pingra-worker");
builder.Services.AddHealthChecks().AddPingraReadinessChecks().AddOwnHeartbeatCheck();

// Kestrel listens on the management port and nowhere else.
var managementPort = builder.Configuration.GetValue<int?>($"{ManagementOptions.SectionName}:Port")
    ?? throw new InvalidOperationException("The Worker needs Management:Port for its health and metrics.");
builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenAnyIP(managementPort));

builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.With<Pingra.Infrastructure.Logging.SecretScrubber>()
    .Enrich.WithProperty("Application", "Pingra.Worker")
    .Enrich.WithProperty("WorkerId", services.GetRequiredService<WorkerIdentity>().Id)
    .WriteTo.Console(LogFormat.For(builder.Environment, "[{Timestamp:HH:mm:ss} {Level:u3}] [{WorkerId}] {SourceContext}: {Message:lj}{NewLine}{Exception}")));

var app = builder.Build();
app.EnsureNoDevelopmentPlaceholders();
app.EnsureSafeOutboundHosts();
app.UsePingraManagementPort(management => management
    .UseHealthChecks("/health/live", Management.Live())
    .UseHealthChecks("/health/ready", Management.Ready()));
await app.RunAsync();
