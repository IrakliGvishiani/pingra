using Pingra.Domain.Checks;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Incidents;

public sealed class IncidentTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Monitor NewMonitor(int failures = 1, int recoveries = 1) => Monitor.Create(
        MonitorName.FromStorage("API"),
        MonitorTarget.Create(MonitorUrl.FromStorage("https://example.com/"), MonitorMethod.GET, null, [])!,
        MonitorSchedule.Create(CheckInterval.FromStorage(300), 10, [])!,
        MonitorExpectations.Create(ExpectedStatus.Default, null, null, failures, recoveries, [])!,
        [],
        _now);

    private static CheckOutcome Failed(CheckErrorType type = CheckErrorType.UnexpectedStatus, int? status = 503) => status is { } code
        ? CheckOutcome.From(new CheckObservation(code, 5, null), new CheckFailure(type, "x"))
        : CheckOutcome.Failed(new CheckFailure(type, "x"));

    private static CheckOutcome Success => CheckOutcome.From(new CheckObservation(200, 5, null), null);

    private static Incident NewIncident() => Incident.Open(NewMonitor(), StateTransition.WentDown, Failed(), _now);

    public static TheoryData<CheckErrorType> ErrorTypes() => [.. Enum.GetValues<CheckErrorType>()];

    [Fact]
    public void Opens_with_its_cause_and_the_first_failed_check()
    {
        var monitor = NewMonitor();
        var incident = Incident.Open(monitor, StateTransition.WentDown, Failed(), _now);
        Assert.Equal(7, incident.Id.Version);
        Assert.Equal((monitor.Id, IncidentStatus.Open, _now, 1), (incident.MonitorId, incident.Status, incident.StartedAt, incident.FailedChecks));
        Assert.Equal((CheckErrorType.UnexpectedStatus, 503), (incident.Cause, incident.LastStatusCode));
        Assert.Equal((null, null), (incident.ResolvedAt, incident.ResolvedReason));
    }

    [Theory]
    [InlineData(StateTransition.None)]
    [InlineData(StateTransition.Recovered)]
    public void Only_going_down_opens_one(StateTransition transition) =>
        Assert.Throws<InvalidOperationException>(() => Incident.Open(NewMonitor(), transition, Failed(), _now));

    [Fact]
    public void A_success_opens_nothing() =>
        Assert.Throws<InvalidOperationException>(() => Incident.Open(NewMonitor(), StateTransition.WentDown, Success, _now));

    [Theory]
    [MemberData(nameof(ErrorTypes))]
    public void Faults_of_pingra_open_extend_and_resolve_nothing(CheckErrorType type)
    {
        var outcome = Failed(type, null);
        Assert.Equal(type is not (CheckErrorType.InternalError or CheckErrorType.ConfigurationError), outcome.AffectsState);
        if (outcome.AffectsState)
        {
            Assert.Equal(type, Incident.Open(NewMonitor(), StateTransition.WentDown, outcome, _now).Cause);
            Assert.True(NewIncident().RecordFailedCheck(outcome));
            return;
        }

        Assert.Throws<InvalidOperationException>(() => Incident.Open(NewMonitor(), StateTransition.WentDown, outcome, _now));
        var incident = NewIncident();
        Assert.False(incident.RecordFailedCheck(outcome));
        Assert.Equal((1, 503, true), (incident.FailedChecks, incident.LastStatusCode, incident.IsOpen));

        // Nor does the monitor report a transition that could do it.
        var down = NewMonitor();
        down.RecordCheck(Failed(), _now);
        Assert.Equal(StateTransition.None, down.RecordCheck(outcome, _now));
        Assert.Equal(StateTransition.None, NewMonitor().RecordCheck(outcome, _now));
    }

    [Fact]
    public void Counts_failed_checks_and_keeps_the_newest_status()
    {
        var incident = NewIncident();
        Assert.True(incident.RecordFailedCheck(Failed(CheckErrorType.UnexpectedStatus, 500)));
        Assert.True(incident.RecordFailedCheck(Failed(CheckErrorType.Timeout, null)));
        Assert.False(incident.RecordFailedCheck(Success));
        Assert.Equal((3, (int?)null, CheckErrorType.UnexpectedStatus), (incident.FailedChecks, incident.LastStatusCode, incident.Cause));
    }

    [Theory]
    [InlineData(ResolvedReason.Recovered)]
    [InlineData(ResolvedReason.MonitorPaused)]
    public void Resolves_once(ResolvedReason reason)
    {
        var incident = NewIncident();
        Assert.True(incident.Resolve(reason, _now.AddMinutes(1)));
        Assert.Equal((IncidentStatus.Resolved, reason, _now.AddMinutes(1)), (incident.Status, incident.ResolvedReason, incident.ResolvedAt));

        Assert.False(incident.Resolve(reason is ResolvedReason.Recovered ? ResolvedReason.MonitorPaused : ResolvedReason.Recovered, _now.AddMinutes(2)));
        Assert.Equal((reason, _now.AddMinutes(1)), (incident.ResolvedReason, incident.ResolvedAt));
        Assert.False(incident.RecordFailedCheck(Failed()));
        Assert.Equal(1, incident.FailedChecks);
    }

    /// <summary>S a success, F a failure, C an unreadable secret, I an internal error. The text is what happens to incidents.</summary>
    [Theory]
    [InlineData(1, 1, "F", "open")]
    [InlineData(2, 1, "FF", "- open")]
    [InlineData(2, 1, "FSF", "- - -")]
    [InlineData(1, 1, "FFF", "open +1 +1")]
    [InlineData(1, 1, "FS", "open resolved")]
    [InlineData(1, 2, "FSS", "open - resolved")]
    [InlineData(1, 2, "FSFSS", "open - +1 - resolved")]
    [InlineData(1, 1, "FSF", "open resolved open")]
    [InlineData(1, 1, "CI", "- -")]
    [InlineData(1, 1, "FCI", "open - -")]
    [InlineData(1, 2, "FSCIS", "open - - - resolved")]
    [InlineData(3, 1, "FCFIF", "- - - - open")]
    [InlineData(1, 1, "SCIS", "- - - -")]
    public void Lifecycle(int failures, int recoveries, string checks, string expected)
    {
        var monitor = NewMonitor(failures, recoveries);
        Incident? open = null;
        var log = new List<string>();
        foreach (var check in checks)
        {
            var outcome = check switch
            {
                'S' => Success,
                'C' => Failed(CheckErrorType.ConfigurationError, null),
                'I' => CheckOutcome.Broken,
                _ => Failed(),
            };
            switch (monitor.RecordCheck(outcome, _now))
            {
                case StateTransition.WentDown:
                    open = Incident.Open(monitor, StateTransition.WentDown, outcome, _now);
                    log.Add("open");
                    break;
                case StateTransition.Recovered:
                    log.Add(open!.Resolve(ResolvedReason.Recovered, _now) ? "resolved" : "?");
                    open = null;
                    break;
                default:
                    log.Add(open?.RecordFailedCheck(outcome) == true ? "+1" : "-");
                    break;
            }
        }

        Assert.Equal(expected, string.Join(' ', log));
    }

    [Fact]
    public void State_changes_only_through_behaviour_methods() =>
        Assert.Empty(typeof(Incident).GetProperties().Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name));
}
