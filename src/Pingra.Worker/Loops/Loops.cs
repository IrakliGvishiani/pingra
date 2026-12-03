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
