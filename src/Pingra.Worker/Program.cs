using Pingra.Infrastructure;
using Pingra.Infrastructure.Alerts;
using Pingra.Infrastructure.Checks;
using Pingra.Infrastructure.Redis;
using Pingra.Infrastructure.Security;
using Pingra.Worker;
using Serilog;

var builder = Host.CreateApplicationBuilder(args);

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

builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.With<Pingra.Infrastructure.Logging.SecretScrubber>()
    .Enrich.WithProperty("Application", "Pingra.Worker")
    .Enrich.WithProperty("WorkerId", services.GetRequiredService<WorkerIdentity>().Id));

var host = builder.Build();
host.EnsureNoDevelopmentPlaceholders();
host.EnsureSafeOutboundHosts();
await host.RunAsync();
