using Microsoft.Extensions.Options;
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

        foreach (var loop in new[] { AlertDispatcherService.Name, MaintenanceService.Name })
        {
            services.AddOptions<LoopOptions>(loop)
                .Bind(configuration.GetSection($"{WorkerOptions.SectionName}:{loop}"))
                .ValidateDataAnnotations()
                .ValidateOnStart();
        }

        services.AddOptions<CheckRunnerOptions>()
            .Bind(configuration.GetSection(CheckRunnerOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate<IOptions<WorkerOptions>>(
                (checks, worker) => checks.ShutdownGracePeriod < worker.Value.ShutdownTimeout,
                "Checks:ShutdownGracePeriod must be shorter than Worker:ShutdownTimeout.")
            .ValidateOnStart();
        services.AddScoped<MonitorCheckJob>();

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
