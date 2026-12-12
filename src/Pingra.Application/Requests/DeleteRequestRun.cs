using Pingra.Application.Common;
using Pingra.Application.Organizations;

namespace Pingra.Application.Requests;

/// <summary>Removes one run from the history. Audited.</summary>
public sealed class DeleteRequestRun(ICurrentTenant tenant, ICurrentApiKey apiKey, IRequestRuns runs, IUnitOfWork unitOfWork, AuditTrail audit)
{
    public Task ExecuteAsync(Guid id, CancellationToken ct)
    {
        RunnerAccess.Ensure(tenant, apiKey);
        return unitOfWork.InTransactionAsync(
            async () =>
            {
                var run = await runs.FindAsync(id, ct) ?? throw GetRequestRun.NotFound();
                runs.Remove(run);
                audit.Record("request_run.deleted", "request_run", run.Id);
                return true;
            },
            ct);
    }
}
