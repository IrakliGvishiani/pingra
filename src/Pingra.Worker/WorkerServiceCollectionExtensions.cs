using Pingra.Infrastructure.Health;
using Microsoft.Extensions.Options;
using Pingra.Domain.Analytics;
using Pingra.Infrastructure.Alerts;
using Pingra.Worker.Alerts;
using Pingra.Worker.Analytics;
using Pingra.Worker.Checks;
using Pingra.Worker.Loops;
using Pingra.Worker.Observability;

namespace Pingra.Worker;

public static class WorkerServiceCollectionExtensions
{
    public static IServiceCollection AddPingraWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(WorkerIdentity.Create());
        services.AddSingleton(TimeProvider.System);

        services.AddOptions<WorkerOptions>()
            .Bind(configuration.GetSection(WorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        foreach (var loop in new[] { RetentionService.Name, RollupService.Name, HeartbeatService.Name, GaugeService.Name })
        {
            services.AddOptions<LoopOptions>(loop)
                .Bind(configuration.GetSection($"{WorkerOptions.SectionName}:{loop}"))
                .ValidateDataAnnotations()
                .ValidateOnStart();
        }

        services.AddOptions<RollupOptions>()
            .Bind(configuration.GetSection(RollupOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(r => r.Trailing >= r.Settle, "Rollups:Trailing must not be shorter than Rollups:Settle.")
            .ValidateOnStart();
        services.AddOptions<RetentionOptions>()
            .Bind(configuration.GetSection(RetentionOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp =>
        {
            var rollups = sp.GetRequiredService<IOptions<RollupOptions>>().Value;
            return new RollupSchedule(rollups.Settle, rollups.Trailing, rollups.HoursPerBatch);
        });
        services.AddSingleton<RollupRun>();
        services.AddSingleton<RetentionRun>();
        services.AddSingleton<OwnHeartbeat>();
        services.AddSingleton<HeartbeatRun>();
        services.AddSingleton<GaugeRun>();
        services.AddMetrics();
        services.AddSingleton<WorkerGauges>();
        services.AddSingleton<OperationalMetrics>();
        services.AddSingleton<CheckMetrics>();
        services.AddSingleton<DeliveryMetrics>();
        services.AddSingleton<RetentionMetrics>();

        services.AddOptions<CheckRunnerOptions>()
            .Bind(configuration.GetSection(CheckRunnerOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate<IOptions<WorkerOptions>>(
                (checks, worker) => checks.ShutdownGracePeriod < worker.Value.ShutdownTimeout,
                "Checks:ShutdownGracePeriod must be shorter than Worker:ShutdownTimeout.")
            .ValidateOnStart();
        services.AddScoped<MonitorCheckJob>();

        services.AddOptions<AlertDispatcherOptions>()
            .Bind(configuration.GetSection(AlertDispatcherOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate<IOptions<WorkerOptions>>(
                (alerts, worker) => alerts.ShutdownGracePeriod < worker.Value.ShutdownTimeout,
                "Alerts:ShutdownGracePeriod must be shorter than Worker:ShutdownTimeout.")
            .Validate<IOptions<AlertOptions>>(
                (dispatcher, alerts) => alerts.Value.WebhookTimeout < dispatcher.SendTimeout,
                "Alerts:WebhookTimeout must be shorter than Alerts:SendTimeout.")
            .ValidateOnStart();
        services.AddScoped<DeliveryJob>();

        services.AddOptions<HostOptions>()
            .Configure<IOptions<WorkerOptions>>((host, worker) =>
                host.ShutdownTimeout = worker.Value.ShutdownTimeout);

        services.AddSingleton<SchemaGate>();
        services.AddHostedService<SchemaGateService>();
        services.AddHostedService<CheckRunnerService>();
        services.AddHostedService<AlertDispatcherService>();
        services.AddHostedService<RollupService>();
        services.AddHostedService<RetentionService>();
        services.AddHostedService<HeartbeatService>();
        services.AddHostedService<GaugeService>();

        return services;
    }
}
