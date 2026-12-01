using Pingra.Domain.Checks;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Incidents;

public enum IncidentStatus
{
    Open,
    Resolved,
}

public enum ResolvedReason
{
    Recovered,
    MonitorPaused,
    MonitorDeleted,
}

/// <summary>
/// A period in which a monitor was down. A monitor has at most one open incident: the flow opens one only when a monitor
/// goes down, and a partial unique index refuses a second one. Outcomes that say nothing about the target never open,
/// extend or resolve anything.
/// </summary>
public sealed class Incident : ITenantEntity
{
    private Incident()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public Guid MonitorId { get; private set; }

    public IncidentStatus Status { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public ResolvedReason? ResolvedReason { get; private set; }

    /// <summary>The error that took the monitor down.</summary>
    public CheckErrorType Cause { get; private set; }

    /// <summary>Of the newest failed check. Null when no answer arrived.</summary>
    public int? LastStatusCode { get; private set; }

    /// <summary>Failed checks while it is open, with the one that opened it.</summary>
    public int FailedChecks { get; private set; }

    public bool IsOpen => Status is IncidentStatus.Open;

    public static Incident Open(Monitor monitor, StateTransition transition, CheckOutcome outcome, DateTimeOffset now)
    {
        if (transition is not StateTransition.WentDown || !Counts(outcome))
        {
            throw new InvalidOperationException("Only a monitor that went down because of its target opens an incident.");
        }

        return new Incident
        {
            Id = Guid.CreateVersion7(now),
            OrganizationId = monitor.OrganizationId,
            MonitorId = monitor.Id,
            Status = IncidentStatus.Open,
            StartedAt = now,
            Cause = outcome.Failure!.Type,
            LastStatusCode = outcome.StatusCode,
            FailedChecks = 1,
        };
    }

    /// <summary>False when it is not open, or when the outcome is not a failure of the target.</summary>
    public bool RecordFailedCheck(CheckOutcome outcome)
    {
        if (!IsOpen || !Counts(outcome))
        {
            return false;
        }

        FailedChecks++;
        LastStatusCode = outcome.StatusCode;
        return true;
    }

    /// <summary>False when it was resolved already. The first reason stays.</summary>
    public bool Resolve(ResolvedReason reason, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return false;
        }

        Status = IncidentStatus.Resolved;
        ResolvedReason = reason;
        ResolvedAt = now;
        return true;
    }

    private static bool Counts(CheckOutcome outcome) => outcome is { Success: false, AffectsState: true };
}
