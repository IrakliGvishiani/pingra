using Microsoft.Extensions.Options;

namespace Pingra.Worker.Loops;

/// <summary>Claims due monitors, performs HTTP checks, stores results and updates incident state (phase 3+).</summary>
public sealed class CheckRunnerService(
    IOptionsMonitor<LoopOptions> options, WorkerIdentity identity, TimeProvider timeProvider, ILogger<CheckRunnerService> logger)
    : HeartbeatLoopService(options, identity, timeProvider, logger)
{
    public const string Name = "CheckRunner";

    public override string LoopName => Name;
}

/// <summary>Delivers pending alert rows from the outbox (email, webhook) with retries (phase 4+).</summary>
public sealed class AlertDispatcherService(
    IOptionsMonitor<LoopOptions> options, WorkerIdentity identity, TimeProvider timeProvider, ILogger<AlertDispatcherService> logger)
    : HeartbeatLoopService(options, identity, timeProvider, logger)
{
    public const string Name = "AlertDispatcher";

    public override string LoopName => Name;
}

/// <summary>Rollups and retention clean-up under a distributed lock (phase 5+).</summary>
public sealed class MaintenanceService(
    IOptionsMonitor<LoopOptions> options, WorkerIdentity identity, TimeProvider timeProvider, ILogger<MaintenanceService> logger)
    : HeartbeatLoopService(options, identity, timeProvider, logger)
{
    public const string Name = "Maintenance";

    public override string LoopName => Name;
}
