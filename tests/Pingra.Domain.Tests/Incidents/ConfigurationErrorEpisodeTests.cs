using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Incidents;

/// <summary>Owners and Admins are told once about an unreadable secret, and again after it was fixed and came back.</summary>
public sealed class ConfigurationErrorEpisodeTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Monitor NewMonitor() => Monitor.Create(
        MonitorName.FromStorage("API"),
        MonitorTarget.Create(MonitorUrl.FromStorage("https://example.com/"), MonitorMethod.GET, null, [])!,
        MonitorSchedule.Create(CheckInterval.FromStorage(300), 10, [])!,
        MonitorExpectations.Create(ExpectedStatus.Default, null, null, 3, 2, [])!,
        [],
        _now);

    private static CheckCompletion Complete(Monitor monitor, CheckOutcome outcome, DateTimeOffset now)
    {
        typeof(Monitor).GetProperty(nameof(Monitor.LeaseOwner))!.SetValue(monitor, "w");
        typeof(Monitor).GetProperty(nameof(Monitor.LeaseUntil))!.SetValue(monitor, now.AddMinutes(1));
        return monitor.CompleteCheck("w", monitor.SettingsVersion, outcome, now, 0);
    }

    private static CheckOutcome Unreadable => CheckOutcome.Failed(new CheckFailure(CheckErrorType.ConfigurationError, "x"));

    private static CheckOutcome Of(char c) => c switch
    {
        'C' => Unreadable,
        'S' => CheckOutcome.From(new CheckObservation(200, 5, null), null),
        'I' => CheckOutcome.Broken,
        _ => CheckOutcome.Failed(new CheckFailure(CheckErrorType.Timeout, "x")),
    };

    [Theory]
    [InlineData("C", "!")]
    [InlineData("CCCC", "!---")]
    [InlineData("SC", "-!")]
    [InlineData("CSC", "!-!")]
    [InlineData("CFC", "!-!")]
    [InlineData("CIC", "!--")]
    [InlineData("CICICI", "!-----")]
    [InlineData("CIICFIC", "!-----!")]
    [InlineData("ICIC", "-!--")]
    [InlineData("CISIC", "!---!")]
    [InlineData("CCSCC", "!--!-")]
    [InlineData("SFI", "---")]
    public void One_notification_for_each_episode(string checks, string expected)
    {
        var monitor = NewMonitor();
        Assert.Equal(expected, string.Concat(checks.Select(c => Complete(monitor, Of(c), _now).SecretsBecameUnreadable ? '!' : '-')));
    }

    /// <summary>"+" marks the result that ends an episode: the people who were told get an all-clear, once.</summary>
    [Theory]
    [InlineData("S", "-")]
    [InlineData("CS", "-+")]
    [InlineData("CCCS", "---+")]
    [InlineData("CSS", "-+-")]
    [InlineData("CF", "-+")]
    [InlineData("CIS", "--+")]
    [InlineData("CIIF", "---+")]
    [InlineData("CSCS", "-+-+")]
    [InlineData("SFSI", "----")]
    [InlineData("ICII", "----")]
    public void One_all_clear_for_each_episode_that_ends(string checks, string expected)
    {
        var monitor = NewMonitor();
        Assert.Equal(expected, string.Concat(checks.Select(c => Complete(monitor, Of(c), _now).SecretsReadableAgain ? '+' : '-')));
    }

    [Fact]
    public void A_result_of_old_settings_or_of_a_paused_monitor_does_not_end_an_episode()
    {
        var monitor = NewMonitor();
        Complete(monitor, Unreadable, _now);
        var version = monitor.SettingsVersion;
        monitor.ReplaceHeaders([], _now);
        typeof(Monitor).GetProperty(nameof(Monitor.LeaseOwner))!.SetValue(monitor, "w");
        typeof(Monitor).GetProperty(nameof(Monitor.LeaseUntil))!.SetValue(monitor, _now.AddMinutes(1));
        Assert.False(monitor.CompleteCheck("w", version, Of('S'), _now, 0).SecretsReadableAgain);

        monitor.Pause(_now);
        Assert.False(Complete(monitor, Of('S'), _now).SecretsReadableAgain);
        Assert.NotNull(monitor.ConfigErrorNotifiedAt);
    }

    [Fact]
    public void The_time_of_the_episode_is_kept_and_cleared()
    {
        var monitor = NewMonitor();
        Assert.Null(monitor.ConfigErrorNotifiedAt);
        Complete(monitor, Unreadable, _now);
        Complete(monitor, Unreadable, _now.AddMinutes(5));
        Assert.Equal(_now, monitor.ConfigErrorNotifiedAt);
        Complete(monitor, Of('S'), _now.AddMinutes(10));
        Assert.Null(monitor.ConfigErrorNotifiedAt);
    }

    [Fact]
    public void A_result_that_does_not_count_changes_nothing()
    {
        var paused = NewMonitor();
        paused.Pause(_now);
        Assert.False(Complete(paused, Unreadable, _now).SecretsBecameUnreadable);
        Assert.Null(paused.ConfigErrorNotifiedAt);

        var edited = NewMonitor();
        var version = edited.SettingsVersion;
        edited.ReplaceHeaders([], _now);
        typeof(Monitor).GetProperty(nameof(Monitor.LeaseOwner))!.SetValue(edited, "w");
        typeof(Monitor).GetProperty(nameof(Monitor.LeaseUntil))!.SetValue(edited, _now.AddMinutes(1));
        Assert.False(edited.CompleteCheck("w", version, Unreadable, _now, 0).SecretsBecameUnreadable);
        Assert.Null(edited.ConfigErrorNotifiedAt);
    }
}
