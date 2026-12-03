using Microsoft.Extensions.Options;
using Pingra.Worker.Loops;

namespace Pingra.Worker.Analytics;

/// <summary>Rolls up raw results at its interval ("Worker:Rollups").</summary>
public sealed class RollupService(
    RollupRun run, IOptionsMonitor<LoopOptions> options, SchemaGate gate, WorkerIdentity identity, TimeProvider timeProvider, ILogger<RollupService> logger)
    : HeartbeatLoopService(options, gate, identity, timeProvider, logger)
{
    public const string Name = "Rollups";

    public override string LoopName => Name;

    protected override Task RunIterationAsync(CancellationToken cancellationToken) => run.ExecuteAsync(cancellationToken);
}
