using Pingra.Application.Common;

namespace Pingra.Application.Monitors;

// Everything is nullable on purpose: missing values become defaults or field errors instead of a parse failure.
// None of these types prints its values, because headers, bodies and URLs may contain credentials.

/// <summary>A secret header without a value keeps the value that is stored under the same name.</summary>
public sealed record MonitorHeaderInput(string? Name = null, string? Value = null, bool? IsSecret = null)
{
    public override string ToString() => nameof(MonitorHeaderInput);
}

public sealed record CreateMonitorInput(
    string? Name = null,
    string? Url = null,
    string? Method = null,
    IReadOnlyList<MonitorHeaderInput?>? Headers = null,
    string? Body = null,
    string? ExpectedStatus = null,
    int? MaxResponseMs = null,
    string? BodyContains = null,
    int? IntervalSeconds = null,
    int? TimeoutSeconds = null,
    int? FailureThreshold = null,
    int? RecoveryThreshold = null)
{
    public override string ToString() => nameof(CreateMonitorInput);
}

/// <summary>A property that is not sent stays unchanged. Null clears the optional ones.</summary>
public sealed record UpdateMonitorInput
{
    public Optional<string> Name { get; init; }

    public Optional<string> Url { get; init; }

    public Optional<string> Method { get; init; }

    public Optional<IReadOnlyList<MonitorHeaderInput?>> Headers { get; init; }

    public Optional<string> Body { get; init; }

    public Optional<string> ExpectedStatus { get; init; }

    public Optional<int?> MaxResponseMs { get; init; }

    public Optional<string> BodyContains { get; init; }

    public Optional<int?> IntervalSeconds { get; init; }

    public Optional<int?> TimeoutSeconds { get; init; }

    public Optional<int?> FailureThreshold { get; init; }

    public Optional<int?> RecoveryThreshold { get; init; }

    public override string ToString() => nameof(UpdateMonitorInput);
}
