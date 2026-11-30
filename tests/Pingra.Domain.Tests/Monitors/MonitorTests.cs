using System.Reflection;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Monitors;

public sealed class MonitorTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _later = _now.AddHours(1);

    private static MonitorTarget Target(MonitorMethod method = MonitorMethod.GET, string? body = null, string url = "https://example.com/") =>
        MonitorTarget.Create(MonitorUrl.FromStorage(url), method, body, [])!;

    private static MonitorSchedule Schedule(int interval = 300, int timeout = 10) =>
        MonitorSchedule.Create(CheckInterval.FromStorage(interval), timeout, [])!;

    private static MonitorExpectations Expectations(int? maxMs = null, string? contains = null, int failures = 3, int recoveries = 2) =>
        MonitorExpectations.Create(ExpectedStatus.Default, maxMs, contains, failures, recoveries, [])!;

    private static Monitor Create(int interval = 300) => Monitor.Create(
        MonitorName.FromStorage("API"), Target(), Schedule(interval), Expectations(), [MonitorHeader.Plain("Accept", "*/*")], _now);

    private static string? Code(Func<List<FieldError>, object?> create)
    {
        var errors = new List<FieldError>();
        var result = create(errors);
        Assert.Equal(errors.Count == 0, result is not null);
        return errors.SingleOrDefault() is { } error ? $"{error.Field}:{error.Code}" : null;
    }

    [Fact]
    public void A_new_monitor_is_unknown_active_and_due_at_once()
    {
        var monitor = Create();
        Assert.Equal(7, monitor.Id.Version);
        Assert.Equal((MonitorState.Unknown, false, 0, 0), (monitor.State, monitor.IsPaused, monitor.ConsecutiveFailures, monitor.ConsecutiveSuccesses));
        Assert.Equal((_now, _now, _now), (monitor.CreatedAt, monitor.UpdatedAt, monitor.NextRunAt));
        Assert.Null(monitor.LastCheckedAt);
        Assert.Null(monitor.LeaseOwner);
        Assert.Null(monitor.LeaseUntil);
        Assert.Equal(("API", "https://example.com/", "200-299"), (monitor.Name.Value, monitor.Url.Value, monitor.ExpectedStatus.Value));
    }

    [Fact]
    public void State_changes_only_through_behaviour_methods()
    {
        Assert.Empty(typeof(Monitor).GetProperties().Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name));
        Assert.Empty(typeof(Monitor).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
    }

    [Fact]
    public void Every_change_is_applied_and_updates_the_timestamp()
    {
        var changes = new Action<Monitor>[]
        {
            m => m.Rename(MonitorName.FromStorage("New"), _later),
            m => m.ChangeTarget(Target(MonitorMethod.POST, "body", "https://example.org/"), _later),
            m => m.ChangeSchedule(Schedule(600, 20), _later),
            m => m.ChangeExpectations(Expectations(500, "ok", 5, 4), _later),
            m => m.ReplaceHeaders([], _later),
            m => m.Pause(_later),
        };
        foreach (var change in changes)
        {
            var monitor = Create();
            change(monitor);
            Assert.Equal((_now, _later), (monitor.CreatedAt, monitor.UpdatedAt));
        }

        var all = Create();
        Array.ForEach(changes, c => c(all));
        Assert.Equal(("New", MonitorMethod.POST, "body", "https://example.org/"), (all.Name.Value, all.Method, all.Body, all.Url.Value));
        Assert.Equal((600, 20), (all.Interval.Seconds, all.TimeoutSeconds));
        Assert.Equal((500, "ok", 5, 4), (all.MaxResponseMs, all.BodyContains, all.FailureThreshold, all.RecoveryThreshold));
        Assert.Empty(all.Headers);
        Assert.True(all.IsPaused);
    }

    [Fact]
    public void Pausing_twice_changes_nothing_the_second_time()
    {
        var monitor = Create();
        Assert.True(monitor.Pause(_now.AddMinutes(1)));
        Assert.False(monitor.Pause(_later));
        Assert.Equal(_now.AddMinutes(1), monitor.UpdatedAt);
    }

    [Fact]
    public void Resuming_makes_a_paused_monitor_due_now()
    {
        var monitor = Create();
        Assert.False(monitor.Resume(_later));
        Assert.Equal((_now, _now), (monitor.NextRunAt, monitor.UpdatedAt));

        monitor.Pause(_now);
        Assert.True(monitor.Resume(_later));
        Assert.Equal((false, _later, _later), (monitor.IsPaused, monitor.NextRunAt, monitor.UpdatedAt));
    }

    [Fact]
    public void A_shorter_interval_brings_the_next_run_forward_and_a_longer_one_does_not_delay_it()
    {
        var monitor = Create();
        typeof(Monitor).GetProperty(nameof(Monitor.NextRunAt))!.SetValue(monitor, _now.AddHours(24));

        monitor.ChangeSchedule(Schedule(600), _now);
        Assert.Equal(_now.AddSeconds(600), monitor.NextRunAt);

        monitor.ChangeSchedule(Schedule(86_400), _now);
        Assert.Equal(_now.AddSeconds(600), monitor.NextRunAt);
    }

    [Fact]
    public void Headers_are_limited_and_unique_regardless_of_case()
    {
        static MonitorHeader[] Many(int count) => [.. Enumerable.Range(0, count).Select(i => MonitorHeader.Plain($"X-{i}", "v"))];
        static string FieldCode(Action action) => Assert.Throws<DomainException>(action).Errors.Single().Code;

        var monitor = Create();
        monitor.ReplaceHeaders(Many(20), _later);
        Assert.Equal(ErrorCodes.TooMany, FieldCode(() => monitor.ReplaceHeaders(Many(21), _later)));
        Assert.Equal(
            ErrorCodes.DuplicateName,
            FieldCode(() => monitor.ReplaceHeaders([MonitorHeader.Plain("X", "1"), MonitorHeader.Plain("x", "2")], _later)));
        Assert.Equal(20, monitor.Headers.Count);
        Assert.Equal("X-3", monitor.FindHeader("x-3")!.Name);
        Assert.Null(monitor.FindHeader("nope"));
    }

    [Fact]
    public void Headers_are_copied_so_that_the_list_of_the_caller_cannot_change_them()
    {
        var list = new List<MonitorHeader> { MonitorHeader.Plain("X", "1") };
        var monitor = Create();
        monitor.ReplaceHeaders(list, _later);
        list.Add(MonitorHeader.Plain("x", "2"));
        Assert.Single(monitor.Headers);
    }

    [Theory]
    [InlineData(MonitorMethod.GET, null, null)]
    [InlineData(MonitorMethod.GET, "", null)]
    [InlineData(MonitorMethod.HEAD, null, null)]
    [InlineData(MonitorMethod.POST, "x", null)]
    [InlineData(MonitorMethod.POST, "a\0b", "body:invalid_format")]
    [InlineData(MonitorMethod.GET, "x", "body:not_allowed_for_method")]
    [InlineData(MonitorMethod.HEAD, "x", "body:not_allowed_for_method")]
    public void A_body_is_allowed_for_POST_only(MonitorMethod method, string? body, string? expected) =>
        Assert.Equal(expected, Code(e => MonitorTarget.Create(MonitorUrl.FromStorage("https://example.com/"), method, body, e)));

    [Theory]
    [InlineData(10_240, 1, null)]
    [InlineData(10_241, 1, "body:too_long")]
    [InlineData(5_120, 2, null)]
    [InlineData(5_121, 2, "body:too_long")]
    public void The_body_is_limited_in_bytes(int characters, int bytesEach, string? expected) => Assert.Equal(
        expected,
        Code(e => MonitorTarget.Create(
            MonitorUrl.FromStorage("https://example.com/"), MonitorMethod.POST, new string(bytesEach == 1 ? 'a' : 'ü', characters), e)));

    [Theory]
    [InlineData(30, 1, null)]
    [InlineData(30, 30, null)]
    [InlineData(60, 60, null)]
    [InlineData(30, 31, "timeoutSeconds:exceeds_interval")]
    [InlineData(300, 0, "timeoutSeconds:out_of_range")]
    [InlineData(300, 61, "timeoutSeconds:out_of_range")]
    public void The_timeout_is_bounded_and_not_above_the_interval(int interval, int timeout, string? expected) =>
        Assert.Equal(expected, Code(e => MonitorSchedule.Create(CheckInterval.FromStorage(interval), timeout, e)));

    [Theory]
    [InlineData(null, 3, 2, null)]
    [InlineData(100, 1, 1, null)]
    [InlineData(60_000, 10, 10, null)]
    [InlineData(99, 3, 2, "maxResponseMs:out_of_range")]
    [InlineData(60_001, 3, 2, "maxResponseMs:out_of_range")]
    [InlineData(null, 0, 2, "failureThreshold:out_of_range")]
    [InlineData(null, 11, 2, "failureThreshold:out_of_range")]
    [InlineData(null, 3, 0, "recoveryThreshold:out_of_range")]
    [InlineData(null, 3, 11, "recoveryThreshold:out_of_range")]
    public void Expectations_are_bounded(int? maxMs, int failures, int recoveries, string? expected) =>
        Assert.Equal(expected, Code(e => MonitorExpectations.Create(ExpectedStatus.Default, maxMs, null, failures, recoveries, e)));

    [Theory]
    [InlineData(200, null)]
    [InlineData(201, "bodyContains:too_long")]
    public void The_body_text_is_limited(int length, string? expected) =>
        Assert.Equal(expected, Code(e => MonitorExpectations.Create(ExpectedStatus.Default, null, new string('a', length), 3, 2, e)));

    [Theory]
    [InlineData("x", null)]
    [InlineData(" ", "name:required")]
    [InlineData("a\nb", "name:invalid_format")]
    public void Names_are_checked(string name, string? expected) => Assert.Equal(expected, Code(e => MonitorName.Parse(name, "name", e)));

    [Fact]
    public void Settings_are_immutable_and_targets_do_not_print_themselves()
    {
        Assert.All(
            new[] { typeof(MonitorName), typeof(MonitorTarget), typeof(MonitorSchedule), typeof(MonitorExpectations) },
            Immutability.AssertImmutable);
        Assert.DoesNotContain("example", Target().ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://example.com/other?x=1", true)]
    [InlineData("HTTPS://EXAMPLE.com:443/", true)]
    [InlineData("http://example.com/", false)]
    [InlineData("https://example.org/", false)]
    [InlineData("https://sub.example.com/", false)]
    [InlineData("https://example.com.evil.example/", false)]
    [InlineData("https://example.com:8443/", false)]
    [InlineData("http://example.com:443/", false)]
    public void A_new_origin_drops_secret_headers_and_keeps_plain_ones(string url, bool sameOrigin)
    {
        var monitor = Create();
        monitor.ReplaceHeaders(
            [MonitorHeader.Plain("Accept", "x"), MonitorHeader.Secret("X-Token", new ProtectedValue("cipher"))], _now);
        var target = MonitorTarget.Create(MonitorUrl.Parse(url, "url", []), MonitorMethod.GET, null, [])!;

        Assert.Equal(sameOrigin, monitor.Url.HasSameOrigin(target.Url));
        monitor.ChangeTarget(target, _later);

        Assert.Equal(sameOrigin ? ["Accept", "X-Token"] : ["Accept"], monitor.Headers.Select(h => h.Name));
    }

    [Theory]
    [InlineData("http://example.com:80/a", "http://EXAMPLE.COM/b", true)]
    [InlineData("https://example.com:8443/a", "https://Example.com:8443/b", true)]
    [InlineData("https://b\u00fccher.example/", "https://xn--bcher-kva.example/", true)]
    [InlineData("https://[::1]:8443/a", "https://[0:0:0:0:0:0:0:1]:8443/b", true)]
    [InlineData("https://[::1]/", "https://[::2]/", false)]
    [InlineData("http://example.com/", "http://example.com:8080/", false)]
    public void Origins_are_compared_after_normalization(string a, string b, bool same)
    {
        Assert.Equal(same, MonitorUrl.Parse(a, "url", [])!.HasSameOrigin(MonitorUrl.Parse(b, "url", [])!));
        Assert.Equal(same, MonitorUrl.Parse(b, "url", [])!.HasSameOrigin(MonitorUrl.Parse(a, "url", [])!));
    }

    private static void AssertRefused(Action change)
    {
        var error = Assert.Throws<DomainException>(change);
        Assert.Equal(("bodyContains", ErrorCodes.BodyContainsNotAllowedForHead), (error.Errors[0].Field, error.Errors[0].Code));
    }

    [Fact]
    public void Head_cannot_be_combined_with_an_expected_text()
    {
        AssertRefused(() => Monitor.Create(
            MonitorName.FromStorage("API"), Target(MonitorMethod.HEAD), Schedule(), Expectations(contains: "ok"), [], _now));

        var monitor = Create();
        monitor.ChangeExpectations(Expectations(contains: "ok"), _now);
        AssertRefused(() => monitor.ChangeTarget(Target(MonitorMethod.HEAD), _later));
        AssertRefused(() => monitor.ChangeTargetAndExpectations(Target(MonitorMethod.HEAD), Expectations(contains: "x"), _later));
        Assert.Equal((MonitorMethod.GET, "ok", _now), (monitor.Method, monitor.BodyContains, monitor.UpdatedAt));

        monitor.ChangeTargetAndExpectations(Target(MonitorMethod.HEAD), Expectations(), _later);
        AssertRefused(() => monitor.ChangeExpectations(Expectations(contains: "x"), _later));
        Assert.Equal((MonitorMethod.HEAD, (string?)null), (monitor.Method, monitor.BodyContains));

        monitor.ChangeTargetAndExpectations(Target(MonitorMethod.POST), Expectations(contains: "ok"), _later);
        Assert.Equal((MonitorMethod.POST, "ok"), (monitor.Method, monitor.BodyContains));
    }

    [Fact]
    public void A_check_can_be_requested_every_ten_seconds()
    {
        var monitor = Create();
        monitor.ScheduleNext(_now, 0);
        monitor.RequestCheck(_now);
        Assert.Equal((_now, _now), (monitor.NextRunAt, monitor.UpdatedAt));

        monitor.ScheduleNext(_now, 0);
        var tooSoon = Assert.Throws<DomainException>(() => monitor.RequestCheck(_now.AddSeconds(10).AddTicks(-1)));
        Assert.Equal((ErrorKind.Conflict, ErrorCodes.CheckNowTooSoon), (tooSoon.Kind, tooSoon.Code));
        Assert.Equal(_now.AddMinutes(5), monitor.NextRunAt);

        monitor.RequestCheck(_now.AddSeconds(10));
        Assert.Equal(_now.AddSeconds(10), monitor.NextRunAt);
    }

    [Fact]
    public void A_paused_monitor_cannot_be_checked_on_request()
    {
        var monitor = Create();
        monitor.Pause(_now);
        var error = Assert.Throws<DomainException>(() => monitor.RequestCheck(_now));
        Assert.Equal((ErrorKind.Conflict, ErrorCodes.MonitorPaused), (error.Kind, error.Code));
        monitor.Resume(_now);
        monitor.RequestCheck(_now); // the refused request does not count
    }
}
