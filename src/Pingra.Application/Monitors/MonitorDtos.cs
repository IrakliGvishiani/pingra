using Pingra.Domain.Monitors;

namespace Pingra.Application.Monitors;

/// <summary>Value is null for a secret header. There is no way to read a stored secret back.</summary>
public sealed record MonitorHeaderDto(string Name, bool IsSecret, bool HasValue, string? Value)
{
    public override string ToString() => Name;
}

public sealed record MonitorDto(
    Guid Id,
    string Name,
    string Url,
    string Method,
    IReadOnlyList<MonitorHeaderDto> Headers,
    string? Body,
    string ExpectedStatus,
    int? MaxResponseMs,
    string? BodyContains,
    int IntervalSeconds,
    int TimeoutSeconds,
    int FailureThreshold,
    int RecoveryThreshold,
    bool IsPaused,
    string State,
    DateTimeOffset? LastCheckedAt,
    int? LastStatusCode,
    int? LastResponseMs,
    string? LastErrorType,
    Guid? OpenIncidentId,
    bool NeedsSecretReentry,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static MonitorDto From(Monitor monitor, Guid? openIncidentId) => new(
        monitor.Id,
        monitor.Name.Value,
        monitor.Url.Value,
        monitor.Method.ToString(),
        [.. monitor.Headers.Select(h => new MonitorHeaderDto(h.Name, h.IsSecret, true, h.PlainValue))],
        monitor.Body,
        monitor.ExpectedStatus.Value,
        monitor.MaxResponseMs,
        monitor.BodyContains,
        monitor.Interval.Seconds,
        monitor.TimeoutSeconds,
        monitor.FailureThreshold,
        monitor.RecoveryThreshold,
        monitor.IsPaused,
        monitor.State.ToString(),
        monitor.LastCheckedAt,
        monitor.LastStatusCode,
        monitor.LastResponseMs,
        monitor.LastErrorType?.ToString(),
        openIncidentId,
        monitor.NeedsSecretReentry,
        monitor.CreatedAt,
        monitor.UpdatedAt);

    public override string ToString() => $"{nameof(MonitorDto)} {Id}";
}

public sealed record MonitorListItemDto(
    Guid Id,
    string Name,
    string Url,
    string Method,
    string State,
    bool IsPaused,
    int IntervalSeconds,
    DateTimeOffset? LastCheckedAt,
    int? LastStatusCode,
    int? LastResponseMs,
    string? LastErrorType,
    Guid? OpenIncidentId,
    bool NeedsSecretReentry);

/// <summary>Counts of all monitors of the organization, regardless of filters. Limit comes from the plan.</summary>
public sealed record MonitorSummaryDto(int Limit, int Total, int Paused, int Unknown, int Up, int Down, int NeedsSecretReentry);

/// <summary>A page as everywhere, plus the summary.</summary>
public sealed record MonitorListDto(
    IReadOnlyList<MonitorListItemDto> Items, int Page, int PageSize, int TotalCount, MonitorSummaryDto Summary);

public sealed record MonitorFilter(MonitorState? State, bool? IsPaused, string? Search);
