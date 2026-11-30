using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Checks;

public sealed class CompleteCheckTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _leaseEnd = _now.AddSeconds(40);

    private static MonitorTarget Target => MonitorTarget.Create(MonitorUrl.FromStorage("https://example.com/"), MonitorMethod.GET, null, [])!;

    private static MonitorSchedule Schedule => MonitorSchedule.Create(CheckInterval.FromStorage(300), 10, [])!;

    private static MonitorExpectations Expectations => MonitorExpectations.Create(ExpectedStatus.Default, null, null, 1, 1, [])!;

    private static CheckOutcome Failure => CheckOutcome.Failed(new CheckFailure(CheckErrorType.Timeout, "x"));

    /// <summary>The lease is written by SQL, see LeaseStore.</summary>
    private static Monitor Leased(string owner = "w1")
    {
        var monitor = Monitor.Create(MonitorName.FromStorage("API"), Target, Schedule, Expectations, [], _now);
        typeof(Monitor).GetProperty(nameof(Monitor.LeaseOwner))!.SetValue(monitor, owner);
        typeof(Monitor).GetProperty(nameof(Monitor.LeaseUntil))!.SetValue(monitor, _leaseEnd);
        return monitor;
    }

    private static void AssertUntouched(Monitor monitor)
    {
        Assert.Equal((MonitorState.Unknown, 0, 0), (monitor.State, monitor.ConsecutiveFailures, monitor.ConsecutiveSuccesses));
        Assert.Null(monitor.LastCheckedAt);
        Assert.Null(monitor.LastErrorType);
    }

    [Fact]
    public void Records_schedules_and_gives_the_lease_back()
    {
        var monitor = Leased();
        var completion = monitor.CompleteCheck("w1", monitor.SettingsVersion, Failure, _now, 1);

        Assert.Equal(new CheckCompletion(CompletionStatus.Recorded, StateTransition.WentDown), completion);
        Assert.Equal((MonitorState.Down, _now.AddSeconds(315)), (monitor.State, monitor.NextRunAt));
        Assert.Equal((null, null), (monitor.LeaseOwner, monitor.LeaseUntil));
        Assert.Equal((null, null, CheckErrorType.Timeout), (monitor.LastStatusCode, monitor.LastResponseMs, monitor.LastErrorType));
    }

    [Fact]
    public void Keeps_the_last_measurement()
    {
        var monitor = Leased();
        monitor.RecordCheck(CheckOutcome.From(new CheckObservation(503, 12, null), new CheckFailure(CheckErrorType.UnexpectedStatus, "x")), _now);
        Assert.Equal((503, 12, CheckErrorType.UnexpectedStatus), (monitor.LastStatusCode, monitor.LastResponseMs, monitor.LastErrorType));
        monitor.RecordCheck(CheckOutcome.From(new CheckObservation(200, 7, null), null), _now);
        Assert.Equal((200, 7, (CheckErrorType?)null), (monitor.LastStatusCode, monitor.LastResponseMs, monitor.LastErrorType));
    }

    [Theory]
    [InlineData("w2", 0)]
    [InlineData("w1", 40)]
    [InlineData("w1", 41)]
    public void Without_the_lease_nothing_changes(string worker, int seconds)
    {
        var monitor = Leased();
        var completion = monitor.CompleteCheck(worker, monitor.SettingsVersion, Failure, _now.AddSeconds(seconds), 0);
        Assert.Equal(new CheckCompletion(CompletionStatus.LeaseLost), completion);
        Assert.Equal(("w1", _leaseEnd, _now), (monitor.LeaseOwner, monitor.LeaseUntil, monitor.NextRunAt));
        AssertUntouched(monitor);
    }

    [Fact]
    public void The_lease_holds_to_its_last_moment() => Assert.Equal(
        CompletionStatus.Recorded,
        Leased() is var m ? m.CompleteCheck("w1", m.SettingsVersion, Failure, _leaseEnd.AddTicks(-1), 0).Status : default);

    [Fact]
    public void A_second_completion_has_no_lease()
    {
        var monitor = Leased();
        monitor.CompleteCheck("w1", monitor.SettingsVersion, Failure, _now, 0);
        Assert.Equal(CompletionStatus.LeaseLost, monitor.CompleteCheck("w1", monitor.SettingsVersion, Failure, _now, 0).Status);
    }

    public static TheoryData<string> Edits() => ["target", "schedule", "expectations", "both", "headers"];

    private static void Edit(Monitor monitor, string edit)
    {
        switch (edit)
        {
            case "target": monitor.ChangeTarget(Target, _now); break;
            case "schedule": monitor.ChangeSchedule(Schedule, _now); break;
            case "expectations": monitor.ChangeExpectations(Expectations, _now); break;
            case "both": monitor.ChangeTargetAndExpectations(Target, Expectations, _now); break;
            default: monitor.ReplaceHeaders([], _now); break;
        }
    }

    [Theory]
    [MemberData(nameof(Edits))]
    public void A_result_about_old_settings_is_discarded_and_the_monitor_is_due(string edit)
    {
        var monitor = Leased();
        var version = monitor.SettingsVersion;
        Edit(monitor, edit);
        Assert.True(monitor.SettingsVersion > version);

        var later = _now.AddSeconds(5);
        Assert.Equal(new CheckCompletion(CompletionStatus.SettingsChanged), monitor.CompleteCheck("w1", version, Failure, later, 0));
        Assert.Equal((later, null, null), (monitor.NextRunAt, monitor.LeaseOwner, monitor.LeaseUntil));
        AssertUntouched(monitor);
    }

    [Fact]
    public void Names_pauses_and_checks_are_not_settings()
    {
        var monitor = Leased();
        var version = monitor.SettingsVersion;
        monitor.Rename(MonitorName.FromStorage("New"), _now);
        monitor.Pause(_now);
        monitor.Resume(_now);
        monitor.RecordCheck(Failure, _now);
        Assert.Equal(version, monitor.SettingsVersion);
    }

    [Theory]
    [InlineData(MonitorState.Unknown, true)]
    [InlineData(MonitorState.Unknown, false)]
    [InlineData(MonitorState.Up, false)]
    [InlineData(MonitorState.Down, true)]
    public void A_result_of_a_paused_monitor_changes_nothing(MonitorState state, bool success)
    {
        var monitor = Leased();
        typeof(Monitor).GetProperty(nameof(Monitor.State))!.SetValue(monitor, state);
        monitor.Pause(_now);

        var outcome = success ? CheckOutcome.From(new CheckObservation(200, 1, null), null) : Failure;
        var completion = monitor.CompleteCheck("w1", monitor.SettingsVersion, outcome, _now.AddSeconds(5), 0);

        Assert.Equal(new CheckCompletion(CompletionStatus.Recorded, StateTransition.None), completion);
        Assert.Equal((state, 0, 0), (monitor.State, monitor.ConsecutiveFailures, monitor.ConsecutiveSuccesses));
        Assert.Equal((null, null, null), (monitor.LastCheckedAt, monitor.LastStatusCode, monitor.LastErrorType));
        Assert.Equal((_now, null, null), (monitor.NextRunAt, monitor.LeaseOwner, monitor.LeaseUntil));
    }

    [Fact]
    public void After_resuming_it_counts_again()
    {
        var monitor = Leased();
        monitor.Pause(_now);
        monitor.Resume(_now);
        Assert.Equal(StateTransition.WentDown, monitor.CompleteCheck("w1", monitor.SettingsVersion, Failure, _now, 0).Transition);
    }
}
