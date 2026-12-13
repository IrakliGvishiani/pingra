using Pingra.Application.Common;
using Pingra.Domain.Organizations;
using Pingra.Domain.Requests;

namespace Pingra.Application.Requests;

/// <summary>
/// Sends one request of a member through the SSRF guard of the check engine (docs/ssrf.md, ADR 0023). Every failure of the network
/// or of the other side is a result with a stable error code; it throws only when <paramref name="ct"/> is cancelled.
/// </summary>
public interface IRequestRunner
{
    Task<RunResult> RunAsync(OutboundRequest request, CancellationToken ct);
}

/// <summary>The history of an organization. Subject to the tenant query filters and to row level security.</summary>
public interface IRequestRuns
{
    void Add(RequestRun run);

    void Remove(RequestRun run);

    Task<RequestRun?> FindAsync(Guid id, CancellationToken ct);

    Task<PagedResult<RequestRunListItemDto>> ListAsync(PageRequest page, CancellationToken ct);

    /// <summary>Deletes all runs but the newest <paramref name="keep"/>.</summary>
    Task TrimAsync(int keep, CancellationToken ct);

    /// <summary>Deletes every run and says how many.</summary>
    Task<int> RemoveAllAsync(CancellationToken ct);
}

/// <summary>Runs per member and per organization (plan), on the shared rate limiter (ADR 0019, ADR 0023).</summary>
public interface IRunLimiter
{
    Task<RunLimitDecision> TakeAsync(Guid userId, Guid organizationId, Plan plan, CancellationToken ct);
}

public sealed record RunLimitDecision(bool Allowed, TimeSpan RetryAfter);

/// <summary>The plan of the organization of this scope.</summary>
public interface ICurrentPlan
{
    Task<Plan> GetAsync(CancellationToken ct);
}

/// <summary>Runs by outcome: a response, an error code, rate_limited or invalid. Never the URL or the host.</summary>
public interface IRequestRunMetrics
{
    void Ran(string outcome);
}

/// <summary>The limits from configuration that the use cases need (RequestRunner section).</summary>
public sealed record RequestRunnerLimits(RequestLimits Request, int MaxQueryParameters, int HistoryBodyBytes);

/// <summary>Stable codes of a run that got no answer. Part of the API contract.</summary>
public static class RunErrorCodes
{
    public const string BlockedAddress = "blocked_address";
    public const string BlockedPort = "blocked_port";
    public const string DnsFailed = "dns_failed";
    public const string ConnectionRefused = "connection_refused";
    public const string ConnectionFailed = "connection_failed";
    public const string TlsError = "tls_error";
    public const string Timeout = "timeout";
    public const string TooManyRedirects = "too_many_redirects";
    public const string RedirectBlocked = "redirect_blocked";
    public const string ResponseTooLarge = "response_too_large";
    public const string DecompressionFailed = "decompression_failed";

    /// <summary>The client went away while the run was going on. Only in the history and the audit: nobody gets this answer.</summary>
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All =
    [
        BlockedAddress, BlockedPort, DnsFailed, ConnectionRefused, ConnectionFailed, TlsError, Timeout, TooManyRedirects, RedirectBlocked,
        ResponseTooLarge, DecompressionFailed,
    ];
}

/// <summary>Why a body is not in the result.</summary>
public static class BodyNotShownReasons
{
    public const string Binary = "binary";
    public const string Empty = "empty";
}

public sealed record RunHop(int StatusCode, string Location);

public sealed record ResponseHeaderDto(string Name, string Value);

/// <summary>Milliseconds. Headers: from sending until the headers of the last answer arrived; body: reading it.</summary>
public sealed record RunTimings(int TotalMs, int? HeadersMs, int? BodyMs);

public sealed record RunError(string Code, string Message);

/// <summary>
/// The answer, or the reason why there is none. The body is text that clients must show as text; a binary body is described, not
/// returned. <see cref="Size"/> counts decompressed bytes that were read, at most the limit (<see cref="Truncated"/>).
/// </summary>
public sealed record RunResult
{
    public int? StatusCode { get; init; }

    public string? Reason { get; init; }

    public RunTimings Timings { get; init; } = new(0, null, null);

    public long? Size { get; init; }

    public bool Truncated { get; init; }

    public IReadOnlyList<RunHop> Redirects { get; init; } = [];

    public IReadOnlyList<ResponseHeaderDto> Headers { get; init; } = [];

    public bool HeadersTruncated { get; init; }

    public string? ContentType { get; init; }

    public string? Body { get; init; }

    public string? BodyNotShown { get; init; }

    public RunError? Error { get; init; }

    public static RunResult Failed(string code, string message, int totalMs, IReadOnlyList<RunHop> redirects) =>
        new() { Error = new RunError(code, message), Timings = new RunTimings(totalMs, null, null), Redirects = redirects };

    /// <summary>The body is what the other side sent.</summary>
    public override string ToString() => $"{nameof(RunResult)} {StatusCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? Error?.Code}";
}

/// <summary>The answer of POST .../requests/run: the result and the id of the history entry.</summary>
public sealed record RunResponseDto(Guid HistoryId, RunResult Result);

public sealed record RequestRunListItemDto(
    Guid Id, string Method, string Url, int? StatusCode, string? ErrorCode, int DurationMs, DateTimeOffset RanAt, Guid UserId);

/// <summary>A header of a stored run; <see cref="Value"/> is null for a secret, whose value was not stored.</summary>
public sealed record StoredHeaderDto(string Name, string? Value, bool ValueStored);

public sealed record RequestRunDto(
    Guid Id,
    string Method,
    string Url,
    IReadOnlyList<StoredHeaderDto> Headers,
    string BodyType,
    string? Body,
    bool BodyOmitted,
    int? StatusCode,
    string? ErrorCode,
    int DurationMs,
    DateTimeOffset RanAt,
    Guid UserId)
{
    public static RequestRunDto From(RequestRun run) => new(
        run.Id,
        run.Method.ToString(),
        run.Url,
        [.. run.Headers.Select(h => new StoredHeaderDto(h.Name, h.Value, h.Value is not null))],
        run.BodyType.ToString().ToLowerInvariant(),
        run.Body,
        run.BodyOmitted,
        run.StatusCode,
        run.ErrorCode,
        run.DurationMs,
        run.RanAt,
        run.UserId);

    public override string ToString() => $"{nameof(RequestRunDto)} {Id}";
}
