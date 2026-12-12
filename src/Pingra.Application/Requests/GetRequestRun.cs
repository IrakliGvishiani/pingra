using Pingra.Application.Common;
using Pingra.Domain.Common;

namespace Pingra.Application.Requests;

/// <summary>One run of the history, to load it into the runner again. Secret values were never stored (ADR 0023).</summary>
public sealed class GetRequestRun(ICurrentTenant tenant, ICurrentApiKey apiKey, IRequestRuns runs)
{
    public async Task<RequestRunDto> ExecuteAsync(Guid id, CancellationToken ct)
    {
        RunnerAccess.Ensure(tenant, apiKey);
        return RequestRunDto.From(await runs.FindAsync(id, ct) ?? throw NotFound());
    }

    internal static DomainException NotFound() => DomainException.NotFound(ErrorCodes.RequestRunNotFound, "The run was not found in the history.");
}
