using Microsoft.Extensions.Options;
using Pingra.Worker.Analytics;

namespace Pingra.Worker.Loops;

/// <summary>Retention: deletes what is old enough, in batches, one worker at a time ("Worker:Maintenance").</summary>
public sealed class MaintenanceService(
    RetentionRun run,
    IOptionsMonitor<LoopOptions> options, SchemaGate gate, WorkerIdentity identity, TimeProvider timeProvider, ILogger<MaintenanceService> logger)
    : HeartbeatLoopService(options, gate, identity, timeProvider, logger)
{
    public const string Name = "Maintenance";

    public override string LoopName => Name;

    protected override Task RunIterationAsync(CancellationToken cancellationToken) => run.ExecuteAsync(cancellationToken);
}
