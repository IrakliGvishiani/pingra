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

        foreach (var loop in new[] { CheckRunnerService.Name, AlertDispatcherService.Name, MaintenanceService.Name })
        {
            services.AddOptions<LoopOptions>(loop)
                .Bind(configuration.GetSection($"{WorkerOptions.SectionName}:{loop}"))
                .ValidateDataAnnotations()
                .ValidateOnStart();
        }

        services.AddOptions<HostOptions>()
            .Configure<Microsoft.Extensions.Options.IOptions<WorkerOptions>>((host, worker) =>
                host.ShutdownTimeout = worker.Value.ShutdownTimeout);

        services.AddHostedService<CheckRunnerService>();
        services.AddHostedService<AlertDispatcherService>();
        services.AddHostedService<MaintenanceService>();

        return services;
    }
}
