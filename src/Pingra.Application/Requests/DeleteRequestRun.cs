using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Common;

namespace Pingra.Application.Requests;

/// <summary>Removes one run from the history: Members their own, Owners and Admins any. Audited.</summary>
public sealed class DeleteRequestRun(
    ICurrentTenant tenant, ICurrentUser user, ICurrentApiKey apiKey, IRequestRuns runs, IUnitOfWork unitOfWork, AuditTrail audit)
{
    public Task ExecuteAsync(Guid id, CancellationToken ct)
    {
        RunnerAccess.Ensure(tenant, apiKey);
        return unitOfWork.InTransactionAsync(
            async () =>
            {
                var run = await runs.FindAsync(id, ct) ?? throw GetRequestRun.NotFound();
                if (!run.CanBeDeletedBy(user.RequireId(), tenant.Role!.Value))
                {
                    throw DomainException.Forbidden();
                }

                runs.Remove(run);
                audit.Record("request_run.deleted", "request_run", run.Id);
                return true;
            },
            ct);
    }
}
