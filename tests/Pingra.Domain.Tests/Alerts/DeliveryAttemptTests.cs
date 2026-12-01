using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Alerts;

public sealed class RetryScheduleTests
{
    [Fact]
    public void The_default_has_six_attempts()
    {
        Assert.Equal(
            ["00:00:30", "00:02:00", "00:10:00", "01:00:00", "06:00:00", null],
            Enumerable.Range(1, 6).Select(n => RetrySchedule.Default.DelayAfter(n)?.ToString()));
        Assert.Equal(6, RetrySchedule.Default.MaxAttempts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(7)]
    public void Outside_the_schedule_there_is_no_delay(int attempts) => Assert.Null(RetrySchedule.Default.DelayAfter(attempts));

    [Fact]
    public void Without_delays_there_is_one_attempt()
    {
        var once = new RetrySchedule([]);
        Assert.Equal((1, null), (once.MaxAttempts, once.DelayAfter(1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Delays_are_positive(int seconds) =>
        Assert.Throws<ArgumentException>(() => new RetrySchedule([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(seconds)]));
}

public sealed class SendResultTests
{
    [Theory]
    [InlineData("status_503")]
    [InlineData("redirect_not_followed")]
    public void A_reason_is_a_code(string reason)
    {
        Assert.Equal((SendStatus.Failed, reason), (SendResult.Failed(reason).Status, SendResult.Failed(reason).Reason));
        Assert.Equal((SendStatus.Refused, reason), (SendResult.Refused(reason).Status, SendResult.Refused(reason).Reason));
        Assert.Null(SendResult.Sent.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Connection refused (10.0.0.1:443)")]
    [InlineData("https://hooks.example.com/secret")]
    [InlineData("bob@example.com")]
    [InlineData("a b")]
    [InlineData("a\nb")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void Nothing_else_can_be_stored_as_a_reason(string text)
    {
        Assert.Throws<ArgumentException>(() => SendResult.Failed(text));
        Assert.Throws<ArgumentException>(() => SendResult.Refused(text));
        Assert.Throws<ArgumentException>(() => SendResult.Rejected(text));
    }
}

public sealed class DeliveryAttemptTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _lease = _now.AddSeconds(50);

    private static AlertDelivery NewDelivery()
    {
        var monitor = Monitor.Create(
            MonitorName.FromStorage("API"),
            MonitorTarget.Create(MonitorUrl.FromStorage("https://example.com/"), MonitorMethod.GET, null, [])!,
            MonitorSchedule.Create(CheckInterval.FromStorage(300), 10, [])!,
            MonitorExpectations.Create(ExpectedStatus.Default, null, null, 1, 1, [])!,
            [],
            _now);
        var incident = Incident.Open(monitor, StateTransition.WentDown, CheckOutcome.Failed(new CheckFailure(CheckErrorType.Timeout, "x")), _now);
        return AlertDelivery.ForIncident(AlertDelivery.NewId(_now), incident, Guid.CreateVersion7(), AlertEvent.Opened, "{}", _now);
    }

    /// <summary>The claim itself is SQL.</summary>
    private static AlertDelivery Claim(AlertDelivery delivery, string worker = "w", DateTimeOffset? until = null)
    {
        typeof(AlertDelivery).GetProperty(nameof(AlertDelivery.LeaseOwner))!.SetValue(delivery, worker);
        typeof(AlertDelivery).GetProperty(nameof(AlertDelivery.LeaseUntil))!.SetValue(delivery, until ?? _lease);
        return delivery;
    }

    private static DeliveryCompletion Complete(AlertDelivery delivery, SendResult result, DateTimeOffset? now = null) =>
        delivery.Complete("w", _lease, result, RetrySchedule.Default, now ?? _now);

    [Fact]
    public void Sent()
    {
        var delivery = Claim(NewDelivery());
        Assert.Equal(DeliveryCompletion.Sent, Complete(delivery, SendResult.Sent, _now.AddSeconds(3)));
        Assert.Equal((DeliveryStatus.Sent, 1, _now.AddSeconds(3)), (delivery.Status, delivery.Attempts, delivery.SentAt!.Value));
        Assert.Equal((null, null, null), (delivery.LastError, delivery.LeaseOwner, delivery.LeaseUntil));
    }

    [Fact]
    public void Failing_attempts_wait_longer_and_longer_and_end()
    {
        var delivery = NewDelivery();
        var now = _now;
        var expected = new[] { 30, 120, 600, 3600, 21600 };
        for (var i = 0; i < expected.Length; i++)
        {
            Claim(delivery);
            Assert.Equal(DeliveryCompletion.WillRetry, Complete(delivery, SendResult.Failed("status_503"), now));
            Assert.Equal((DeliveryStatus.Failed, i + 1, "status_503"), (delivery.Status, delivery.Attempts, delivery.LastError));
            Assert.Equal(now.AddSeconds(expected[i]), delivery.NextAttemptAt);
            Assert.Equal((null, null, null), (delivery.LeaseOwner, delivery.LeaseUntil, delivery.SentAt));
            now = delivery.NextAttemptAt;
        }

        Claim(delivery);
        Assert.Equal(DeliveryCompletion.Dead, Complete(delivery, SendResult.Failed("timeout"), now));
        Assert.Equal((DeliveryStatus.Dead, 6, "timeout", null), (delivery.Status, delivery.Attempts, delivery.LastError, delivery.LeaseOwner));
        Assert.Null(delivery.SentAt);
    }

    [Fact]
    public void A_retry_that_works_forgets_the_error()
    {
        var delivery = Claim(NewDelivery());
        Complete(delivery, SendResult.Failed("timeout"));
        Claim(delivery);
        Assert.Equal(DeliveryCompletion.Sent, Complete(delivery, SendResult.Sent));
        Assert.Equal((DeliveryStatus.Sent, 2, null), (delivery.Status, delivery.Attempts, delivery.LastError));
    }

    [Fact]
    public void Refused_is_dead_at_once_and_not_an_attempt()
    {
        var delivery = Claim(NewDelivery());
        Assert.Equal(DeliveryCompletion.Dead, Complete(delivery, SendResult.Refused("channel_disabled")));
        Assert.Equal((DeliveryStatus.Dead, 0, "channel_disabled", null), (delivery.Status, delivery.Attempts, delivery.LastError, delivery.LeaseOwner));
    }

    [Fact]
    public void Rejected_is_dead_at_once_and_an_attempt()
    {
        var delivery = Claim(NewDelivery());
        Assert.Equal(DeliveryCompletion.Dead, Complete(delivery, SendResult.Rejected("status_404")));
        Assert.Equal((DeliveryStatus.Dead, 1, "status_404", null), (delivery.Status, delivery.Attempts, delivery.LastError, delivery.LeaseOwner));
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData(-5, 30)]
    [InlineData(0, 30)]
    [InlineData(10, 30)] // never earlier than the schedule
    [InlineData(300, 300)]
    [InlineData(3600, 3600)]
    [InlineData(3601, 3600)]
    [InlineData(9_000_000, 3600)]
    public void The_other_side_can_ask_for_a_longer_pause_up_to_an_hour(int? asked, int seconds)
    {
        var delivery = Claim(NewDelivery());
        Complete(delivery, SendResult.Failed("status_429", asked is { } s ? TimeSpan.FromSeconds(s) : null));
        Assert.Equal(_now.AddSeconds(seconds), delivery.NextAttemptAt);
    }

    [Fact]
    public void Interrupted_attempts_use_up_the_schedule()
    {
        var delivery = NewDelivery();
        var attempts = typeof(AlertDelivery).GetProperty(nameof(AlertDelivery.Attempts))!; // counted by the claim
        attempts.SetValue(delivery, 5);
        Assert.False(delivery.IsExhausted(RetrySchedule.Default));
        attempts.SetValue(delivery, 6);
        Assert.True(delivery.IsExhausted(RetrySchedule.Default));
        Claim(delivery);
        Assert.Equal(DeliveryCompletion.Dead, Complete(delivery, SendResult.Refused("interrupted")));
        Assert.Equal((DeliveryStatus.Dead, 6, "interrupted"), (delivery.Status, delivery.Attempts, delivery.LastError));
    }

    [Fact]
    public void Only_the_worker_that_holds_this_lease_completes()
    {
        var never = NewDelivery();
        var other = Claim(NewDelivery(), "other");
        var again = Claim(NewDelivery(), until: _lease.AddSeconds(50)); // the same worker, a later claim
        foreach (var delivery in new[] { never, other, again })
        {
            var (owner, until) = (delivery.LeaseOwner, delivery.LeaseUntil);
            Assert.False(delivery.IsHeldBy("w", _lease));
            Assert.Equal(DeliveryCompletion.LeaseLost, Complete(delivery, SendResult.Sent));
            Assert.Equal((DeliveryStatus.Pending, 0, owner, until), (delivery.Status, delivery.Attempts, delivery.LeaseOwner, delivery.LeaseUntil));
        }
    }

    [Fact]
    public void A_lease_that_ended_still_counts_while_nobody_took_it()
    {
        var delivery = Claim(NewDelivery());
        Assert.Equal(DeliveryCompletion.Sent, Complete(delivery, SendResult.Sent, _lease.AddMinutes(5)));
    }

    [Fact]
    public void What_is_sent_or_dead_stays_so()
    {
        foreach (var end in new[] { SendResult.Sent, SendResult.Rejected("status_410"), SendResult.Refused("channel_disabled") })
        {
            var delivery = Claim(NewDelivery());
            Complete(delivery, end);
            var status = delivery.Status;
            Claim(delivery);
            Assert.False(delivery.IsHeldBy("w", _lease));
            Assert.Equal(DeliveryCompletion.LeaseLost, Complete(delivery, SendResult.Failed("timeout")));
            Assert.Equal(status, delivery.Status);
        }
    }
}
