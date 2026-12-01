using Microsoft.Extensions.Options;
using Pingra.Infrastructure.Alerts;
using Pingra.Worker.Alerts;
using Pingra.Worker.Checks;
using Pingra.Worker.Loops;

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

        services.AddOptions<LoopOptions>(MaintenanceService.Name)
            .Bind(configuration.GetSection($"{WorkerOptions.SectionName}:{MaintenanceService.Name}"))
            .ValidateDataAnnotations()
            .ValidateOnStart();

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
        services.AddHostedService<MaintenanceService>();

        return services;
    }
}
