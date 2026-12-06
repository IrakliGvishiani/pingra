using Microsoft.Extensions.Hosting;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;
using Serilog.Formatting.Json;

namespace Pingra.Infrastructure.Logging;

/// <summary>
/// How the hosts write their console log (C2): readable lines in Development, one JSON object per line everywhere else, so a
/// log collector gets every property (CorrelationId, WorkerId, ...) as a field. Both pass exception texts through the scrubber.
/// </summary>
public static class LogFormat
{
    public static ITextFormatter For(IHostEnvironment environment, string developmentTemplate) => new ScrubbedExceptions(
        environment.IsDevelopment()
            ? new MessageTemplateTextFormatter(developmentTemplate, System.Globalization.CultureInfo.InvariantCulture)
            : new JsonFormatter(renderMessage: true, formatProvider: System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// The scrubber cleans properties; an exception is written by the formatter, from its text. This puts a cleaned copy of that
    /// text in its place.
    /// </summary>
    private sealed class ScrubbedExceptions(ITextFormatter inner) : ITextFormatter
    {
        public void Format(LogEvent logEvent, TextWriter output)
        {
            if (logEvent.Exception is not { } exception)
            {
                inner.Format(logEvent, output);
                return;
            }

            var text = exception.ToString();
            var scrubbed = SecretScrubber.Redact(text);
            inner.Format(
                ReferenceEquals(text, scrubbed)
                    ? logEvent
                    : new LogEvent(
                        logEvent.Timestamp,
                        logEvent.Level,
                        new RedactedException(scrubbed),
                        logEvent.MessageTemplate,
                        logEvent.Properties.Select(p => new LogEventProperty(p.Key, p.Value)),
                        logEvent.TraceId ?? default,
                        logEvent.SpanId ?? default),
                output);
        }
    }

    /// <summary>Stands in for an exception whose text contained a secret: it prints the cleaned text.</summary>
    private sealed class RedactedException(string text) : Exception
    {
        public override string ToString() => text;
    }
}
