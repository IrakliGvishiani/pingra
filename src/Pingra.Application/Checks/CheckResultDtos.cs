namespace Pingra.Application.Checks;

/// <summary>Status, time and error are null when there is none. The worker that ran the check is not public.</summary>
public sealed record CheckResultDto(
    long Id, DateTimeOffset CheckedAt, bool Success, int? StatusCode, int? ResponseMs, string? ErrorType, string? ErrorMessage);

/// <summary>Everything after Failures is null when there is nothing to calculate from. InternalError and ConfigurationError are not counted.</summary>
public sealed record MonitorStatsDto(
    string Range,
    DateTimeOffset From,
    DateTimeOffset To,
    int Total,
    int Failures,
    double? UptimePercent,
    double? AverageMs,
    int? MinMs,
    int? MaxMs,
    int? P95Ms);
