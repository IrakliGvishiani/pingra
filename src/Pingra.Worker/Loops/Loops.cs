using Microsoft.Extensions.Options;

namespace Pingra.Worker.Loops;

/// <summary>Delivers pending alert rows from the outbox (email, webhook) with retries (phase 4+).</summary>
public sealed class AlertDispatcherService(
    IOptionsMonitor<LoopOptions> options, SchemaGate gate, WorkerIdentity identity, TimeProvider timeProvider, ILogger<AlertDispatcherService> logger)
    : HeartbeatLoopService(options, gate, identity, timeProvider, logger)
{
    public const string Name = "AlertDispatcher";

    public override string LoopName => Name;
}

/// <summary>Rollups and retention clean-up under a distributed lock (phase 5+).</summary>
public sealed class MaintenanceService(
    IOptionsMonitor<LoopOptions> options, SchemaGate gate, WorkerIdentity identity, TimeProvider timeProvider, ILogger<MaintenanceService> logger)
    : HeartbeatLoopService(options, gate, identity, timeProvider, logger)
{
    public const string Name = "Maintenance";

    public override string LoopName => Name;
}
