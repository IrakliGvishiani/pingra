using Microsoft.Extensions.Options;
using Pingra.Worker.Analytics;

namespace Pingra.Worker.Loops;

/// <summary>Retention: deletes what is old enough, in batches, one worker at a time ("Worker:Retention").</summary>
public sealed class RetentionService(
    RetentionRun run,
    IOptionsMonitor<LoopOptions> options, SchemaGate gate, WorkerIdentity identity, TimeProvider timeProvider, ILogger<RetentionService> logger)
    : IntervalLoopService(options, gate, identity, timeProvider, logger)
{
    public const string Name = "Retention";

    public override string LoopName => Name;

    protected override Task RunIterationAsync(CancellationToken cancellationToken) => run.ExecuteAsync(cancellationToken);
}

/// <summary>The heartbeat of this worker ("Worker:Heartbeat", every 15 seconds).</summary>
public sealed class HeartbeatService(
    HeartbeatRun run,
    IOptionsMonitor<LoopOptions> options, SchemaGate gate, WorkerIdentity identity, TimeProvider timeProvider, ILogger<HeartbeatService> logger)
    : IntervalLoopService(options, gate, identity, timeProvider, logger)
{
    public const string Name = "Heartbeat";

    public override string LoopName => Name;

    protected override Task RunIterationAsync(CancellationToken cancellationToken) => run.ExecuteAsync(cancellationToken);
}

/// <summary>Samples the gauges of this worker ("Worker:Gauges", every 15 seconds).</summary>
public sealed class GaugeService(
    GaugeRun run,
    IOptionsMonitor<LoopOptions> options, SchemaGate gate, WorkerIdentity identity, TimeProvider timeProvider, ILogger<GaugeService> logger)
    : IntervalLoopService(options, gate, identity, timeProvider, logger)
{
    public const string Name = "Gauges";

    public override string LoopName => Name;

    protected override Task RunIterationAsync(CancellationToken cancellationToken) => run.ExecuteAsync(cancellationToken);
}
