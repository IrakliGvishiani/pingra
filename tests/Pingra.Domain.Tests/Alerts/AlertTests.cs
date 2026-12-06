using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;
using Pingra.Domain.Common;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Domain.Tests.Alerts;

public sealed class WebhookUrlTests
{
    private static string? Code(string? value, params string[] httpHosts)
    {
        var errors = new List<FieldError>();
        var url = WebhookUrl.Parse(value, "target", httpHosts.Contains, errors);
        Assert.Equal(errors.Count == 0, url is not null);
        return errors.SingleOrDefault()?.Code;
    }

    [Theory]
    [InlineData("https://example.com/hook", null)]
    [InlineData("https://example.com:8443/hook?token=1", null)]
    [InlineData("http://example.com/hook", "scheme_not_allowed")]
    [InlineData("http://demo-target:8080/hook", null)]
    [InlineData("http://DEMO-TARGET:8080/hook", null)]
    [InlineData("http://demo-target.example.com/", "scheme_not_allowed")]
    [InlineData("http://demo-target./", "scheme_not_allowed")]
    [InlineData("ftp://example.com/", "scheme_not_allowed")]
    [InlineData("https://user:pass@example.com/", "credentials_not_allowed")]
    [InlineData("https://example.com/…", "invalid_value")]
    [InlineData("example.com", "invalid_format")]
    [InlineData("", "required")]
    [InlineData(null, "required")]
    public void Needs_https_except_for_opened_hosts(string? value, string? code) => Assert.Equal(code, Code(value, "demo-target"));

    [Fact]
    public void Is_not_too_long() => Assert.Equal("too_long", Code("https://example.com/" + new string('a', 2048)));

    [Fact]
    public void Shows_scheme_and_host_only()
    {
        var url = WebhookUrl.Parse("https://Hooks.example.com:8443/T0/secret-path?token=secret#x", "target", _ => false, [])!;
        Assert.Equal("https://hooks.example.com/…", url.Mask());
        Assert.Equal("https://hooks.example.com/…", url.ToString());
    }
}

public sealed class AlertChannelTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _later = _now.AddHours(1);

    private static AlertChannel NewEmail() =>
        AlertChannel.Email("Mail", EmailAddress.FromStorage("bob@example.com"), ChannelScope.AllMonitors, _now);

    private static ProtectedWebhookUrl Url(string url = "https://example.com/hook") =>
        WebhookUrl.FromStorage(url).Protect(text => new ProtectedValue("sealed:" + text.Length));

    private static AlertChannel NewWebhook() =>
        AlertChannel.Webhook("Hook", Url(), new ProtectedValue("cipher"), ChannelScope.Selected, _now);

    [Fact]
    public void A_new_channel_is_enabled()
    {
        var email = NewEmail();
        Assert.Equal((7, ChannelType.Email, "Mail", "bob@example.com"), (email.Id.Version, email.Type, email.Name, email.Target));
        Assert.Equal((true, ChannelScope.AllMonitors, _now, _now), (email.IsEnabled, email.Scope, email.CreatedAt, email.UpdatedAt));
        Assert.Null(email.SigningSecret);
        Assert.Equal((ChannelScope.Selected, "cipher"), (NewWebhook().Scope, NewWebhook().SigningSecret!.Ciphertext));
    }

    [Fact]
    public void Every_change_is_applied_and_updates_the_timestamp()
    {
        var channel = NewWebhook();
        foreach (var change in new Action<AlertChannel>[]
        {
            c => c.Rename("New", _later),
            c => c.ChangeTarget(Url("https://example.org/"), _later),
            c => c.ChangeScope(ChannelScope.AllMonitors, _later),
            c => c.SetEnabled(false, _later),
            c => c.RotateSecret(new ProtectedValue("second"), _later),
        })
        {
            change(channel);
            Assert.Equal(_later, channel.UpdatedAt);
        }

        Assert.Equal(("New", "https://example.org/…", ChannelScope.AllMonitors, false, "second"), (channel.Name, channel.Target, channel.Scope, channel.IsEnabled, channel.SigningSecret!.Ciphertext));
    }

    [Fact]
    public void A_target_has_to_fit_the_type()
    {
        Assert.Throws<InvalidOperationException>(() => NewEmail().ChangeTarget(Url(), _later));
        Assert.Throws<InvalidOperationException>(() => NewWebhook().ChangeTarget(EmailAddress.FromStorage("a@b.cd"), _later));
    }

    [Fact]
    public void The_url_of_a_webhook_is_kept_masked_and_encrypted()
    {
        var channel = NewWebhook();
        Assert.Equal(("https://example.com/…", "sealed:24"), (channel.Target, channel.TargetCiphertext!.Ciphertext));
        channel.ChangeTarget(Url("https://example.org/a/b?token=1"), _later);
        Assert.Equal(("https://example.org/…", "sealed:31"), (channel.Target, channel.TargetCiphertext!.Ciphertext));
        Assert.Equal("https://example.org/…", Url("https://example.org/a/b?token=1").ToString());
        Assert.Null(NewEmail().TargetCiphertext);
    }

    [Theory]
    [InlineData(0, "test_too_soon")]
    [InlineData(9.999, "test_too_soon")]
    [InlineData(10, null)]
    [InlineData(3600, null)]
    public void One_test_in_ten_seconds(double seconds, string? code)
    {
        var channel = NewWebhook();
        channel.RequestTest(_now);
        Assert.Equal(_now, channel.TestRequestedAt);
        var error = Record.Exception(() => channel.RequestTest(_now.AddSeconds(seconds))) as DomainException;
        Assert.Equal(code, error?.Code);
        Assert.Equal(code is null ? _now.AddSeconds(seconds) : _now, channel.TestRequestedAt);
    }

    [Fact]
    public void A_disabled_channel_is_not_tested()
    {
        var channel = NewWebhook();
        channel.SetEnabled(false, _now);
        Assert.Equal((ErrorKind.Conflict, "channel_disabled"), (Assert.Throws<DomainException>(() => channel.RequestTest(_now)) is var e ? (e.Kind, e.Code) : default));
        Assert.Null(channel.TestRequestedAt);
    }

    [Fact]
    public void Only_webhooks_have_a_secret()
    {
        var error = Assert.Throws<DomainException>(() => NewEmail().RotateSecret(new ProtectedValue("x"), _later));
        Assert.Equal((ErrorKind.Conflict, "channel_has_no_secret"), (error.Kind, error.Code));
    }

    [Theory]
    [InlineData(" ", "required")]
    [InlineData(null, "required")]
    [InlineData("ok", null)]
    public void Names(string? name, string? code)
    {
        var errors = new List<FieldError>();
        AlertChannel.ParseName(name, "name", errors);
        Assert.Equal(code, errors.SingleOrDefault()?.Code);
    }

    [Fact]
    public void Names_are_not_too_long()
    {
        var errors = new List<FieldError>();
        AlertChannel.ParseName(new string('n', 101), "name", errors);
        Assert.Equal("too_long", errors.Single().Code);
    }

    [Fact]
    public void Nothing_prints_the_target_or_the_secret()
    {
        Assert.Equal("b***@example.com", NewEmail().MaskedTarget());
        Assert.Equal("https://example.com/…", NewWebhook().MaskedTarget());
        Assert.All(new[] { NewEmail().ToString(), NewWebhook().ToString() }, s =>
        {
            Assert.DoesNotContain("example", s, StringComparison.Ordinal);
            Assert.DoesNotContain("cipher", s, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void State_changes_only_through_behaviour_methods() =>
        Assert.Empty(typeof(AlertChannel).GetProperties().Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name));
}

public sealed class AlertDeliveryTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Monitor NewMonitor() => Monitor.Create(
        MonitorName.FromStorage("API"),
        MonitorTarget.Create(MonitorUrl.FromStorage("https://example.com/"), MonitorMethod.GET, null, [])!,
        MonitorSchedule.Create(CheckInterval.FromStorage(300), 10, [])!,
        MonitorExpectations.Create(ExpectedStatus.Default, null, null, 1, 1, [])!,
        [],
        _now);

    private static Incident NewIncident() => Incident.Open(
        NewMonitor(), StateTransition.WentDown, CheckOutcome.Failed(new CheckFailure(CheckErrorType.Timeout, "x")), _now);

    [Theory]
    [InlineData(AlertEvent.Opened)]
    [InlineData(AlertEvent.Resolved)]
    public void A_delivery_for_an_incident_is_due_at_once(AlertEvent alertEvent)
    {
        var (id, channel, incident) = (AlertDelivery.NewId(_now), Guid.CreateVersion7(), NewIncident());
        var delivery = AlertDelivery.ForIncident(id, incident, channel, alertEvent, "{}", _now);
        Assert.Equal((id, incident.Id, channel, alertEvent), (delivery.Id, delivery.IncidentId, delivery.ChannelId, delivery.Event));
        Assert.Equal((DeliveryStatus.Pending, 0, _now, _now), (delivery.Status, delivery.Attempts, delivery.NextAttemptAt, delivery.CreatedAt));
        Assert.Equal((null, null, null, null), (delivery.SentAt, delivery.LastError, delivery.LeaseOwner, delivery.RecipientUserId));
    }

    [Theory]
    [InlineData(AlertEvent.Test)]
    [InlineData(AlertEvent.ConfigurationError)]
    public void Other_events_do_not_belong_to_an_incident(AlertEvent alertEvent) => Assert.Throws<ArgumentException>(
        () => AlertDelivery.ForIncident(AlertDelivery.NewId(_now), NewIncident(), Guid.CreateVersion7(), alertEvent, "{}", _now));

    [Fact]
    public void A_test_belongs_to_nothing_but_its_channel()
    {
        var channel = AlertChannel.Email("Mail", EmailAddress.FromStorage("bob@example.com"), ChannelScope.AllMonitors, _now);
        var delivery = AlertDelivery.ForTest(AlertDelivery.NewId(_now), channel, "{}", _now);
        Assert.Equal((channel.Id, AlertEvent.Test, DeliveryStatus.Pending), (delivery.ChannelId!.Value, delivery.Event, delivery.Status));
        Assert.Equal((null, null, null), (delivery.IncidentId, delivery.MonitorId, delivery.RecipientUserId));
    }

    [Theory]
    [InlineData(AlertEvent.ConfigurationError)]
    [InlineData(AlertEvent.ConfigurationFixed)]
    public void A_message_about_secrets_goes_to_a_person_and_belongs_to_the_monitor(AlertEvent alertEvent)
    {
        var (monitor, user) = (NewMonitor(), Guid.CreateVersion7());
        var delivery = AlertDelivery.ForConfiguration(AlertDelivery.NewId(_now), monitor, user, alertEvent, "{}", _now);
        Assert.Equal((monitor.Id, user, alertEvent), (delivery.MonitorId, delivery.RecipientUserId, delivery.Event));
        Assert.Equal((null, null), (delivery.IncidentId, delivery.ChannelId));
    }

    [Theory]
    [InlineData(AlertEvent.Opened)]
    [InlineData(AlertEvent.Resolved)]
    [InlineData(AlertEvent.Test)]
    public void Other_events_do_not_go_to_a_person(AlertEvent alertEvent) => Assert.Throws<ArgumentOutOfRangeException>(
        () => AlertDelivery.ForConfiguration(AlertDelivery.NewId(_now), NewMonitor(), Guid.CreateVersion7(), alertEvent, "{}", _now));

    [Fact]
    public void The_payload_is_not_printed() => Assert.DoesNotContain(
        "leak", AlertDelivery.ForIncident(AlertDelivery.NewId(_now), NewIncident(), Guid.Empty, AlertEvent.Opened, "leak", _now).ToString(), StringComparison.Ordinal);

    [Fact]
    public void The_plan_limits_channels()
    {
        var free = Plan.Seed.Single(p => p.Id == Plan.FreeId);
        free.EnsureRoomForChannel(0);
        var error = Assert.Throws<DomainException>(() => free.EnsureRoomForChannel(1));
        Assert.Equal(("plan_limit_reached", 1, 1), (error.Code, (int)error.Extensions["limit"], (int)error.Extensions["usage"]));
    }

    [Theory]
    [InlineData("https://example.com/a/b?token=1", "https://example.com/a/b")]
    [InlineData("https://example.com:8443/?x", "https://example.com:8443/")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("https://[::1]:8443/a?b", "https://[::1]:8443/a")]
    public void A_url_can_be_shown_without_its_query(string url, string expected) =>
        Assert.Equal(expected, MonitorUrl.Parse(url, "url", [])!.WithoutQuery);
}
