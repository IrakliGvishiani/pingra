using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Checks;

/// <summary>The state machine of a monitor. S is a successful check, F a failed one.</summary>
public sealed class MonitorCheckTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Monitor Create(int failures = 3, int recoveries = 2, int interval = 300) => Monitor.Create(
        MonitorName.FromStorage("API"),
        MonitorTarget.Create(MonitorUrl.FromStorage("https://example.com/"), MonitorMethod.GET, null, [])!,
        MonitorSchedule.Create(CheckInterval.FromStorage(interval), 10, [])!,
        MonitorExpectations.Create(ExpectedStatus.Default, null, null, failures, recoveries, [])!,
        [],
        _now);

    private static CheckOutcome Success => CheckOutcome.From(new CheckObservation(200, 10, null), null);

    private static CheckOutcome Failure => CheckOutcome.Failed(new CheckFailure(CheckErrorType.Timeout, "x"));

    private static string Run(Monitor monitor, string checks) => string.Join(' ', checks.Select(c =>
    {
        var transition = monitor.RecordCheck(c == 'S' ? Success : Failure, _now);
        return transition is StateTransition.None ? $"{monitor.State}" : $"{monitor.State}!{transition}";
    }));

    [Theory]
    [InlineData(3, 2, "S", "Up")]
    [InlineData(3, 2, "F", "Unknown")]
    [InlineData(3, 2, "FF", "Unknown Unknown")]
    [InlineData(3, 2, "FFF", "Unknown Unknown Down!WentDown")]
    [InlineData(3, 2, "FFS", "Unknown Unknown Up")]
    [InlineData(3, 2, "SFF", "Up Up Up")]
    [InlineData(3, 2, "SFFF", "Up Up Up Down!WentDown")]
    [InlineData(3, 2, "SFFFF", "Up Up Up Down!WentDown Down")]
    [InlineData(3, 2, "SFFSFF", "Up Up Up Up Up Up")]
    [InlineData(3, 2, "SFFSFFF", "Up Up Up Up Up Up Down!WentDown")]
    [InlineData(3, 2, "FFFS", "Unknown Unknown Down!WentDown Down")]
    [InlineData(3, 2, "FFFSS", "Unknown Unknown Down!WentDown Down Up!Recovered")]
    [InlineData(3, 2, "FFFSFS", "Unknown Unknown Down!WentDown Down Down Down")]
    [InlineData(3, 2, "FFFSFSS", "Unknown Unknown Down!WentDown Down Down Down Up!Recovered")]
    [InlineData(3, 2, "FFFSSFFF", "Unknown Unknown Down!WentDown Down Up!Recovered Up Up Down!WentDown")]
    [InlineData(1, 1, "F", "Down!WentDown")]
    [InlineData(1, 1, "SF", "Up Down!WentDown")]
    [InlineData(1, 1, "SFS", "Up Down!WentDown Up!Recovered")]
    [InlineData(1, 1, "FSFS", "Down!WentDown Up!Recovered Down!WentDown Up!Recovered")]
    [InlineData(2, 1, "SFF", "Up Up Down!WentDown")]
    [InlineData(2, 2, "SFSFF", "Up Up Up Up Down!WentDown")]
    [InlineData(1, 2, "FSS", "Down!WentDown Down Up!Recovered")]
    public void Transitions(int failures, int recoveries, string checks, string expected) =>
        Assert.Equal(expected, Run(Create(failures, recoveries), checks));

    [Theory]
    [InlineData("")]
    [InlineData("S")]
    [InlineData("FF")]
    [InlineData("FFF")]
    [InlineData("FFFS")]
    public void An_internal_error_changes_neither_state_nor_counters(string before)
    {
        var monitor = Create(3, 2);
        Run(monitor, before);
        var expected = (monitor.State, monitor.ConsecutiveFailures, monitor.ConsecutiveSuccesses);

        for (var i = 0; i < 12; i++)
        {
            Assert.Equal(StateTransition.None, monitor.RecordCheck(CheckOutcome.Broken, _now.AddMinutes(i)));
        }

        Assert.Equal(expected, (monitor.State, monitor.ConsecutiveFailures, monitor.ConsecutiveSuccesses));
        Assert.Equal((CheckErrorType.InternalError, _now.AddMinutes(11)), (monitor.LastErrorType, monitor.LastCheckedAt));
    }

    [Fact]
    public void Between_failures_an_internal_error_does_not_break_the_row()
    {
        var monitor = Create(3);
        Run(monitor, "SFF");
        monitor.RecordCheck(CheckOutcome.Broken, _now);
        Assert.Equal("Down!WentDown", Run(monitor, "F"));
    }

    public static TheoryData<CheckErrorType> ErrorTypes() => [.. Enum.GetValues<CheckErrorType>()];

    /// <summary>A new type has to be decided on here.</summary>
    [Theory]
    [MemberData(nameof(ErrorTypes))]
    public void Only_faults_of_pingra_say_nothing_about_the_target(CheckErrorType type)
    {
        var affects = type is not (CheckErrorType.InternalError or CheckErrorType.ConfigurationError);
        Assert.Equal(affects, CheckOutcome.Failed(new CheckFailure(type, "x")).AffectsState);

        var monitor = Create(1, 1);
        Run(monitor, "S");
        Assert.Equal(affects ? StateTransition.WentDown : StateTransition.None, monitor.RecordCheck(CheckOutcome.Failed(new CheckFailure(type, "x")), _now));
        Assert.Equal(affects ? MonitorState.Down : MonitorState.Up, monitor.State);
        Assert.Equal(type, monitor.LastErrorType);
    }

    [Fact]
    public void An_unreadable_key_takes_no_monitor_down_however_long_it_lasts()
    {
        var monitor = Create(1, 1);
        var unreadable = CheckOutcome.Failed(new CheckFailure(CheckErrorType.ConfigurationError, "x"));
        for (var i = 0; i < 50; i++)
        {
            Assert.Equal(StateTransition.None, monitor.RecordCheck(unreadable, _now.AddMinutes(i)));
        }

        Assert.Equal((MonitorState.Unknown, 0), (monitor.State, monitor.ConsecutiveFailures));
    }

    [Fact]
    public void Threshold_ten_needs_exactly_ten()
    {
        var monitor = Create(10, 10);
        Run(monitor, "SFFFFFFFFF");
        Assert.Equal((MonitorState.Up, 9), (monitor.State, monitor.ConsecutiveFailures));
        Assert.Equal("Down!WentDown", Run(monitor, "F"));
        Run(monitor, "SSSSSSSSS");
        Assert.Equal((MonitorState.Down, 9), (monitor.State, monitor.ConsecutiveSuccesses));
        Assert.Equal("Up!Recovered", Run(monitor, "S"));
    }

    [Fact]
    public void Counters_reset_each_other_and_the_time_is_kept()
    {
        var monitor = Create();
        Run(monitor, "SS");
        Assert.Equal((0, 2), (monitor.ConsecutiveFailures, monitor.ConsecutiveSuccesses));
        Run(monitor, "F");
        Assert.Equal((1, 0), (monitor.ConsecutiveFailures, monitor.ConsecutiveSuccesses));
        monitor.RecordCheck(Success, _now.AddMinutes(5));
        Assert.Equal((0, 1, _now.AddMinutes(5)), (monitor.ConsecutiveFailures, monitor.ConsecutiveSuccesses, monitor.LastCheckedAt));
        Assert.Equal(_now, monitor.UpdatedAt); // a check is not an edit
    }

    [Fact]
    public void A_lowered_threshold_applies_to_the_next_check()
    {
        var monitor = Create(10);
        Run(monitor, "SFFFFF");
        monitor.ChangeExpectations(MonitorExpectations.Create(ExpectedStatus.Default, null, null, 2, 2, [])!, _now);
        Assert.Equal(MonitorState.Up, monitor.State);
        Assert.Equal("Down!WentDown", Run(monitor, "F"));
    }

    [Theory]
    [InlineData(30, 0, 30)]
    [InlineData(30, 1, 33)]
    [InlineData(30, -1, 27)]
    [InlineData(30, 0.5, 31.5)]
    [InlineData(100, 1, 110)]
    [InlineData(150, 1, 165)]
    [InlineData(300, 1, 315)]
    [InlineData(300, -1, 285)]
    [InlineData(86400, 1, 86415)]
    [InlineData(86400, -1, 86385)]
    [InlineData(300, 99, 315)]
    [InlineData(300, -99, 285)]
    [InlineData(300, double.NaN, 300)]
    public void The_next_run_is_one_interval_away_with_a_small_bounded_jitter(int interval, double jitter, double expectedSeconds)
    {
        var monitor = Create(interval: interval);
        monitor.ScheduleNext(_now, jitter);
        Assert.Equal(expectedSeconds, (monitor.NextRunAt - _now).TotalSeconds, 3);
    }

    [Fact]
    public void Missed_intervals_are_not_caught_up()
    {
        var monitor = Create(interval: 60);
        var muchLater = _now.AddHours(8);
        monitor.ScheduleNext(muchLater, 0);
        Assert.Equal(muchLater.AddSeconds(60), monitor.NextRunAt);
    }
}
