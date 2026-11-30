using Pingra.Domain.Common;

namespace Pingra.Domain.Checks;

/// <summary>One recorded check. Never changes. Belongs to the organization of its monitor.</summary>
public sealed class CheckResult : ITenantEntity
{
    public const int MaxWorkerIdLength = 64;

    private CheckResult()
    {
    }

    public long Id { get; private set; }

    public Guid MonitorId { get; private set; }

    public Guid OrganizationId { get; private set; }

    public DateTimeOffset CheckedAt { get; private set; }

    public bool Success { get; private set; }

    public int? StatusCode { get; private set; }

    public int? ResponseMs { get; private set; }

    public CheckErrorType? ErrorType { get; private set; }

    public string? ErrorMessage { get; private set; }

    public string WorkerId { get; private set; } = string.Empty;

    public static CheckResult Create(Monitor monitor, CheckOutcome outcome, string workerId, DateTimeOffset now) => new()
    {
        MonitorId = monitor.Id,
        OrganizationId = monitor.OrganizationId,
        CheckedAt = now,
        Success = outcome.Success,
        StatusCode = outcome.StatusCode,
        ResponseMs = outcome.ResponseMs,
        ErrorType = outcome.Failure?.Type,
        ErrorMessage = outcome.Failure?.Message,
        WorkerId = workerId,
    };
}
