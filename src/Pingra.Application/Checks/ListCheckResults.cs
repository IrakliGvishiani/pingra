using Pingra.Application.Common;
using Pingra.Application.Monitors;
using Pingra.Domain.Common;

namespace Pingra.Application.Checks;

/// <summary>Subject to the tenant query filters.</summary>
public interface ICheckResultQueries
{
    /// <summary>The newest first. From is included, to is not.</summary>
    Task<PagedResult<CheckResultDto>> ListAsync(
        Guid monitorId, DateTimeOffset? from, DateTimeOffset? to, PageRequest page, CancellationToken ct);

    /// <summary>The newest ones since then, at most max.</summary>
    Task<IReadOnlyList<Domain.Checks.CheckSample>> ReadSamplesAsync(Guid monitorId, DateTimeOffset from, int max, CancellationToken ct);
}

public sealed class ListCheckResults(IMonitors monitors, ICheckResultQueries results)
{
    public async Task<PagedResult<CheckResultDto>> ExecuteAsync(
        Guid monitorId, DateTimeOffset? from, DateTimeOffset? to, PageRequest page, CancellationToken ct)
    {
        if (from >= to)
        {
            throw DomainException.Invalid(new FieldError("from", ErrorCodes.OutOfRange, "Must be before \"to\"."));
        }

        _ = await monitors.FindAsync(monitorId, ct) ?? throw MonitorErrors.NotFound();
        return await results.ListAsync(monitorId, from?.ToUniversalTime(), to?.ToUniversalTime(), page, ct);
    }
}
