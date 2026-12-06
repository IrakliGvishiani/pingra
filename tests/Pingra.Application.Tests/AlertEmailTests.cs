using Pingra.Application.Alerts;
using Pingra.Application.Email;
using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;
using Pingra.Domain.Incidents;
using Pingra.Domain.Monitors;

namespace Pingra.Application.Tests;

/// <summary>From the real entities to the message, through the payload as it is stored.</summary>
public sealed class AlertEmailTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 14, 0, 0, TimeSpan.FromHours(2));
    private static readonly OrganizationLabel _organization = new(Guid.CreateVersion7(), "Acme & Söhne", "acme");

    private readonly AlertEmail _template = new(new WebOptions { BaseUrl = "https://pingra.example/" });

    private static Monitor NewMonitor(string name = "Payments", string url = "https://example.com/pay?token=in-the-query") => Monitor.Create(
        MonitorName.FromStorage(name),
        MonitorTarget.Create(MonitorUrl.FromStorage(url), MonitorMethod.GET, null, [])!,
        MonitorSchedule.Create(CheckInterval.FromStorage(300), 10, [])!,
        MonitorExpectations.Create(ExpectedStatus.Default, null, null, 1, 1, [])!,
        [MonitorHeader.Secret("X-Token", new ProtectedValue("v1:k:secret-cipher"))],
        _now);

    private static Incident NewIncident(Monitor monitor, CheckErrorType cause = CheckErrorType.UnexpectedStatus, int? status = 503) => Incident.Open(
        monitor,
        StateTransition.WentDown,
        status is { } code
            ? CheckOutcome.From(new CheckObservation(code, 5, null), new CheckFailure(cause, "x"))
            : CheckOutcome.Failed(new CheckFailure(cause, "x")),
        _now);

    private EmailMessage Build(AlertEvent alertEvent, Incident? incident, Monitor? monitor)
    {
        var json = AlertPayload.Write(Guid.CreateVersion7(), alertEvent, incident, monitor, _organization, _now);
        return _template.Build("bob@example.com", alertEvent, AlertPayload.Read(json));
    }

    private (EmailMessage Message, Incident Incident) Opened(Monitor? monitor = null, CheckErrorType cause = CheckErrorType.UnexpectedStatus, int? status = 503)
    {
        monitor ??= NewMonitor();
        var incident = NewIncident(monitor, cause, status);
        return (Build(AlertEvent.Opened, incident, monitor), incident);
    }

    private EmailMessage Resolved(TimeSpan after)
    {
        var monitor = NewMonitor();
        var incident = NewIncident(monitor);
        incident.Resolve(ResolvedReason.Recovered, _now + after);
        return Build(AlertEvent.Resolved, incident, monitor);
    }

    [Fact]
    public void Down()
    {
        var (message, incident) = Opened();
        Assert.Equal(("bob@example.com", "[Pingra] Payments is DOWN"), (message.To, message.Subject));
        Assert.Equal(
            $"""
            Payments is down.

            Organization: Acme & Söhne
            Monitor: Payments
            URL: https://example.com/pay
            Cause: Unexpected status code
            Last status code: 503
            Since: 2026-12-01 12:00:00 UTC

            View the incident: https://pingra.example/o/acme/incidents/{incident.Id}

            """.ReplaceLineEndings("\n"),
            message.TextBody);
        Assert.Contains($"<a href=\"https://pingra.example/o/acme/incidents/{incident.Id}\">View the incident</a>", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("<td>2026-12-01 12:00:00 UTC</td>", message.HtmlBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "0 s")]
    [InlineData(59, "59 s")]
    [InlineData(60, "1 min 0 s")]
    [InlineData(200, "3 min 20 s")]
    [InlineData(3600, "1 h 0 min")]
    [InlineData(86399, "23 h 59 min")]
    [InlineData(180000, "2 d 2 h")]
    public void Up_with_the_duration(int seconds, string duration)
    {
        var message = Resolved(TimeSpan.FromSeconds(seconds));
        Assert.Equal($"[Pingra] Payments is back UP after {duration}", message.Subject);
        Assert.Contains($"Duration: {duration}\n", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Payments is back up.", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Down since: 2026-12-01 12:00:00 UTC\n", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("Failed checks: 1\n", message.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_an_answer_there_is_no_status_code()
    {
        var text = Opened(cause: CheckErrorType.Timeout, status: null).Message.TextBody;
        Assert.Contains("Cause: No complete answer in time\nLast status code: none\n", text, StringComparison.Ordinal);
    }

    public static TheoryData<CheckErrorType> Causes() =>
        [.. Enum.GetValues<CheckErrorType>().Where(t => t is not (CheckErrorType.InternalError or CheckErrorType.ConfigurationError))];

    [Theory]
    [MemberData(nameof(Causes))]
    public void Every_cause_has_a_text_for_people(CheckErrorType cause) =>
        Assert.Matches("\nCause: [A-Z][a-z ]+ [a-z ]+\n", Opened(cause: cause, status: null).Message.TextBody);

    [Fact]
    public void An_unreadable_secret_leads_to_the_monitor()
    {
        var monitor = NewMonitor();
        var message = Build(AlertEvent.ConfigurationError, null, monitor);
        Assert.Equal("[Pingra] Payments cannot be checked", message.Subject);
        Assert.Contains($"View the monitor: https://pingra.example/o/acme/monitors/{monitor.Id}\n", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("enter its secret headers again", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("If that does not help", message.TextBody, StringComparison.Ordinal); // the key may be gone on the server
        Assert.Contains("a separate message", message.TextBody, StringComparison.Ordinal); // an all-clear will come
    }

    [Fact]
    public void The_all_clear_says_that_the_monitor_is_checked_again()
    {
        var monitor = NewMonitor();
        var message = Build(AlertEvent.ConfigurationFixed, null, monitor);
        Assert.Equal("[Pingra] Payments is checked again", message.Subject);
        Assert.Contains("can read the secret settings of Payments again", message.TextBody, StringComparison.Ordinal);
        Assert.Contains($"View the monitor: https://pingra.example/o/acme/monitors/{monitor.Id}\n", message.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public void A_test_names_the_organization()
    {
        var message = Build(AlertEvent.Test, null, null);
        Assert.Equal("[Pingra] Test message", message.Subject);
        Assert.Contains("Organization: Acme & Söhne\n", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("https://pingra.example/o/acme/channels", message.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_secret_is_in_a_message()
    {
        var monitor = NewMonitor(url: "https://example.com/pay?token=in-the-query&user=in-the-query");
        var messages = new[]
        {
            Opened(monitor).Message, Resolved(TimeSpan.FromMinutes(1)), Build(AlertEvent.ConfigurationError, null, monitor), Build(AlertEvent.ConfigurationFixed, null, monitor),
            Build(AlertEvent.Test, null, null),
        };
        Assert.All(messages, m => Assert.All(
            new[] { "in-the-query", "?", "X-Token", "secret-cipher" },
            s => Assert.DoesNotContain(s, $"{m.Subject} {m.TextBody} {m.HtmlBody}", StringComparison.Ordinal)));
    }

    [Fact]
    public void Markup_is_encoded_and_a_subject_has_one_line()
    {
        var message = Opened(NewMonitor("<b>x</b>\r\nBcc: evil@example.com")).Message;
        Assert.Equal("[Pingra] <b>x</b>  Bcc: evil@example.com is DOWN", message.Subject);
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Acme &amp; S", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void A_payload_that_does_not_fit_its_event_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => Build(AlertEvent.Opened, null, NewMonitor()));
        Assert.Throws<InvalidOperationException>(() => Build(AlertEvent.Resolved, NewIncident(NewMonitor()), NewMonitor()));
        Assert.Throws<InvalidOperationException>(() => Build(AlertEvent.ConfigurationError, null, null));
        Assert.Throws<InvalidOperationException>(() => Build(AlertEvent.ConfigurationFixed, null, null));
    }
}
