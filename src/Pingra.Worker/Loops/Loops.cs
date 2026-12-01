using Microsoft.Extensions.Options;

namespace Pingra.Worker.Loops;

/// <summary>Rollups and retention clean-up under a distributed lock (phase 5+).</summary>
public sealed class MaintenanceService(
    IOptionsMonitor<LoopOptions> options, SchemaGate gate, WorkerIdentity identity, TimeProvider timeProvider, ILogger<MaintenanceService> logger)
    : HeartbeatLoopService(options, gate, identity, timeProvider, logger)
{
    public const string Name = "Maintenance";

    public override string LoopName => Name;
}
