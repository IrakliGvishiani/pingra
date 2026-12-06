using Pingra.Application.Alerts;
using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;

namespace Pingra.Application.Incidents;

/// <summary>
/// What the end of a check, or a pause, means for the incident of a monitor and for the people who are told. Runs inside
/// the transaction of its caller, which holds the row lock of the monitor. So there is either all of it or nothing.
/// </summary>
public sealed class IncidentTracker(IIncidents incidents, AlertEnqueuer alerts)
{
    /// <summary>True when an incident opened or closed, which visitors of status pages see.</summary>
    public async Task<bool> ApplyAsync(Monitor monitor, CheckCompletion completion, CheckOutcome outcome, DateTimeOffset now, CancellationToken ct)
    {
        if (completion.SecretsBecameUnreadable)
        {
            await alerts.EnqueueConfigurationErrorAsync(monitor, now, ct);
        }

        if (completion.SecretsReadableAgain)
        {
            await alerts.EnqueueConfigurationFixedAsync(monitor, now, ct);
        }

        if (!outcome.AffectsState)
        {
            return false;
        }

        var open = await incidents.FindOpenAsync(monitor.Id, ct);
        switch (completion.Transition)
        {
            case StateTransition.WentDown:
                var opened = open is null;
                open = OpenOrExtend(open, monitor, outcome, now);
                await alerts.EnqueueAsync(open, monitor, AlertEvent.Opened, now, ct);
                return opened;

            case StateTransition.Recovered when open is not null:
                open.Resolve(ResolvedReason.Recovered, now);
                await alerts.EnqueueAsync(open, monitor, AlertEvent.Resolved, now, ct);
                return true;

            default:
                open?.RecordFailedCheck(outcome);
                return false;
        }
    }

    /// <summary>Nobody is told: somebody paused it on purpose.</summary>
    public async Task PauseAsync(Monitor monitor, DateTimeOffset now, CancellationToken ct) =>
        (await incidents.FindOpenAsync(monitor.Id, ct))?.Resolve(ResolvedReason.MonitorPaused, now);

    private Incident OpenOrExtend(Incident? open, Monitor monitor, CheckOutcome outcome, DateTimeOffset now)
    {
        if (open is not null)
        {
            open.RecordFailedCheck(outcome);
            return open;
        }

        var incident = Incident.Open(monitor, StateTransition.WentDown, outcome, now);
        incidents.Add(incident);
        return incident;
    }
}
