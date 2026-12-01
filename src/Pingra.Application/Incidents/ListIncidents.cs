using Pingra.Application.Common;
using Pingra.Domain.Common;
using Pingra.Domain.Incidents;

namespace Pingra.Application.Incidents;

public sealed class ListIncidents(IIncidentQueries queries)
{
    public Task<PagedResult<IncidentListItemDto>> ExecuteAsync(string? status, Guid? monitorId, PageRequest page, CancellationToken ct) =>
        queries.ListAsync(new IncidentFilter(ReadStatus(status), monitorId), page, ct);

    private static IncidentStatus? ReadStatus(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return Enum.TryParse<IncidentStatus>(value, out var status) && status.ToString() == value
            ? status
            : throw DomainException.Invalid(new FieldError("status", ErrorCodes.InvalidValue, "Must be one of Open, Resolved."));
    }
}
