using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;

namespace Pingra.Infrastructure.Logging;

/// <summary>
/// The last line of defence: Pingra does not log headers, bodies or tokens, but if a key or an access token ever ends up in a
/// log property (a name typed into the wrong field, an exception message), it is cut out before any sink sees it. API keys keep
/// their non-secret prefix, so a leak can still be traced to the key that has to be revoked (ADR 0018). Both hosts use it.
/// </summary>
public sealed partial class SecretScrubber : ILogEventEnricher
{
    public static string Redact(string text)
    {
        if (!text.Contains("pgr_", StringComparison.Ordinal) && !text.Contains("eyJ", StringComparison.Ordinal))
        {
            return text;
        }

        return JwtPattern().Replace(ApiKeyPattern().Replace(text, "$1_[redacted]"), "[redacted-jwt]");
    }

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var (name, value) in logEvent.Properties.ToList())
        {
            var scrubbed = Scrub(value);
            if (!ReferenceEquals(scrubbed, value))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, scrubbed));
            }
        }
    }

    /// <summary>Returns the same instance when nothing changed.</summary>
    private static LogEventPropertyValue Scrub(LogEventPropertyValue value)
    {
        switch (value)
        {
            case ScalarValue { Value: string text }:
                var redacted = Redact(text);
                return ReferenceEquals(redacted, text) || redacted == text ? value : new ScalarValue(redacted);
            case SequenceValue sequence:
                var items = sequence.Elements.Select(Scrub).ToList();
                return items.SequenceEqual(sequence.Elements) ? value : new SequenceValue(items);
            case StructureValue structure:
                var properties = structure.Properties.Select(p => new LogEventProperty(p.Name, Scrub(p.Value))).ToList();
                return properties.Zip(structure.Properties).All(p => ReferenceEquals(p.First.Value, p.Second.Value))
                    ? value
                    : new StructureValue(properties, structure.TypeTag);
            case DictionaryValue dictionary:
                var entries = dictionary.Elements.Select(e => new KeyValuePair<ScalarValue, LogEventPropertyValue>(e.Key, Scrub(e.Value))).ToList();
                return entries.Zip(dictionary.Elements).All(e => ReferenceEquals(e.First.Value, e.Second.Value))
                    ? value
                    : new DictionaryValue(entries);
            default:
                return value;
        }
    }

    // Wider than the exact key format on purpose: anything that looks like a key loses everything after its prefix.
    [GeneratedRegex(@"\b(pgr_[A-Za-z0-9]{4,})_[A-Za-z0-9]{8,}")]
    private static partial Regex ApiKeyPattern();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{4,}\.eyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]+")]
    private static partial Regex JwtPattern();
}
