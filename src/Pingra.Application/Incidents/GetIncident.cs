using Pingra.Domain.Common;

namespace Pingra.Application.Incidents;

public sealed class GetIncident(IIncidentQueries queries)
{
    public async Task<IncidentDto> ExecuteAsync(Guid id, CancellationToken ct) =>
        await queries.FindAsync(id, ct)
        ?? throw DomainException.NotFound(ErrorCodes.IncidentNotFound, "The incident does not exist.");
}
