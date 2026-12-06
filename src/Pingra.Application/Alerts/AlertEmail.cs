using System.Globalization;
using System.Net;
using Pingra.Application.Email;
using Pingra.Domain.Alerts;
using Pingra.Domain.Checks;

namespace Pingra.Application.Alerts;

/// <summary>Subject and bodies of alert emails. All inserted values are HTML-encoded. Uses the payload only, so it contains no more.</summary>
public sealed class AlertEmail(WebOptions web)
{
    public EmailMessage Build(string to, AlertEvent alertEvent, AlertPayload payload) => alertEvent switch
    {
        AlertEvent.Opened => Opened(to, payload),
        AlertEvent.Resolved => Resolved(to, payload),
        AlertEvent.ConfigurationError => ConfigurationError(to, payload),
        AlertEvent.ConfigurationFixed => ConfigurationFixed(to, payload),
        AlertEvent.Test => Test(to, payload),
        _ => throw new ArgumentOutOfRangeException(nameof(alertEvent)),
    };

    private EmailMessage Opened(string to, AlertPayload payload)
    {
        var (incident, monitor) = Parts(payload);
        return Compose(
            to,
            $"{monitor.Name} is DOWN",
            $"{monitor.Name} is down.",
            [
                .. About(payload, monitor),
                ("Cause", Describe(incident.Cause)),
                ("Last status code", incident.LastStatusCode?.ToString(CultureInfo.InvariantCulture) ?? "none"),
                ("Since", Utc(incident.StartedAt)),
            ],
            "View the incident",
            IncidentLink(payload, incident));
    }

    private EmailMessage Resolved(string to, AlertPayload payload)
    {
        var (incident, monitor) = Parts(payload);
        var resolvedAt = incident.ResolvedAt ?? throw Incomplete();
        var duration = Duration(resolvedAt - incident.StartedAt);
        return Compose(
            to,
            $"{monitor.Name} is back UP after {duration}",
            $"{monitor.Name} is back up.",
            [
                .. About(payload, monitor),
                ("Cause", Describe(incident.Cause)),
                ("Last status code", incident.LastStatusCode?.ToString(CultureInfo.InvariantCulture) ?? "none"),
                ("Down since", Utc(incident.StartedAt)),
                ("Up since", Utc(resolvedAt)),
                ("Duration", duration),
                ("Failed checks", incident.FailedChecks.ToString(CultureInfo.InvariantCulture)),
            ],
            "View the incident",
            IncidentLink(payload, incident));
    }

    private EmailMessage ConfigurationError(string to, AlertPayload payload)
    {
        var monitor = payload.Monitor ?? throw Incomplete();
        return Compose(
            to,
            $"{monitor.Name} cannot be checked",
            $"Pingra cannot read the secret settings of {monitor.Name}, so it is not checked. Please enter its secret headers again. "
            + "If that does not help, the key that protected them may be missing on the server: ask the people who run Pingra. "
            + "You will get a separate message when the monitor is checked again.",
            [.. About(payload, monitor), ("Noticed", Utc(payload.CreatedAt))],
            "View the monitor",
            Link(payload, $"monitors/{monitor.Id}"));
    }

    private EmailMessage ConfigurationFixed(string to, AlertPayload payload)
    {
        var monitor = payload.Monitor ?? throw Incomplete();
        return Compose(
            to,
            $"{monitor.Name} is checked again",
            $"Pingra can read the secret settings of {monitor.Name} again, and the monitor is checked as before.",
            [.. About(payload, monitor), ("Since", Utc(payload.CreatedAt))],
            "View the monitor",
            Link(payload, $"monitors/{monitor.Id}"));
    }

    private EmailMessage Test(string to, AlertPayload payload) => Compose(
        to,
        "Test message",
        "This is a test of an alert channel. Alerts will arrive like this one.",
        [("Organization", payload.Organization.Name), ("Sent", Utc(payload.CreatedAt))],
        "View the channels",
        Link(payload, "channels"));

    private static EmailMessage Compose(
        string to, string subject, string text, IReadOnlyList<(string Label, string Value)> facts, string action, string link)
    {
        static string E(string value) => WebUtility.HtmlEncode(value);

        var lines = string.Concat(facts.Select(f => $"{f.Label}: {f.Value}\n"));
        var rows = string.Concat(facts.Select(f => $"<tr><td style=\"padding-right:1rem\">{E(f.Label)}</td><td>{E(f.Value)}</td></tr>\n"));
        var html = $"""
            <!doctype html>
            <html lang="en"><body style="font-family:sans-serif;max-width:36rem">
            <p>{E(text)}</p>
            <table>
            {rows}</table>
            <p><a href="{E(link)}">{E(action)}</a></p>
            </body></html>
            """;
        return new EmailMessage(to, $"[Pingra] {OneLine(subject)}", $"{text}\n\n{lines}\n{action}: {link}\n", html);
    }

    private static IEnumerable<(string Label, string Value)> About(AlertPayload payload, AlertPayload.MonitorPart monitor) =>
        [("Organization", payload.Organization.Name), ("Monitor", monitor.Name), ("URL", monitor.Url)];

    private static (AlertPayload.IncidentPart Incident, AlertPayload.MonitorPart Monitor) Parts(AlertPayload payload) =>
        (payload.Incident ?? throw Incomplete(), payload.Monitor ?? throw Incomplete());

    private static InvalidOperationException Incomplete() => new("The payload does not fit its event.");

    private string IncidentLink(AlertPayload payload, AlertPayload.IncidentPart incident) => Link(payload, $"incidents/{incident.Id}");

    private string Link(AlertPayload payload, string path) =>
        $"{web.BaseUrl.TrimEnd('/')}/o/{Uri.EscapeDataString(payload.Organization.Slug)}/{path}";

    /// <summary>A subject is a header. A line break would begin another one.</summary>
    private static string OneLine(string text) => new([.. text.Select(c => char.IsControl(c) ? ' ' : c)]);

    private static string Utc(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

    private static string Duration(TimeSpan time) => time switch
    {
        { TotalDays: >= 1 } => $"{(int)time.TotalDays} d {time.Hours} h",
        { TotalHours: >= 1 } => $"{time.Hours} h {time.Minutes} min",
        { TotalMinutes: >= 1 } => $"{time.Minutes} min {time.Seconds} s",
        _ => $"{Math.Max(0, (int)time.TotalSeconds)} s",
    };

    private static string Describe(string cause) => cause switch
    {
        nameof(CheckErrorType.Timeout) => "No complete answer in time",
        nameof(CheckErrorType.Dns) => "The host name could not be resolved",
        nameof(CheckErrorType.Connect) => "The connection failed",
        nameof(CheckErrorType.Tls) => "The secure connection failed",
        nameof(CheckErrorType.UnexpectedStatus) => "Unexpected status code",
        nameof(CheckErrorType.TooSlow) => "The answer was too slow",
        nameof(CheckErrorType.BodyMismatch) => "The response did not contain the expected text",
        nameof(CheckErrorType.Blocked) => "The target address is not allowed",
        nameof(CheckErrorType.TooManyRedirects) => "Too many redirects",
        _ => cause,
    };
}
