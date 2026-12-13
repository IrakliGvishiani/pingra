using System.Globalization;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Requests;

/// <summary>Removes the whole history of the organization: Owners and Admins only. Audited with the number of runs.</summary>
public sealed class ClearRequestRuns(ICurrentTenant tenant, ICurrentApiKey apiKey, IRequestRuns runs, IUnitOfWork unitOfWork, AuditTrail audit)
{
    public Task<int> ExecuteAsync(CancellationToken ct)
    {
        RunnerAccess.Ensure(tenant, apiKey);
        if (!OrganizationPermissions.Can(tenant.Role!.Value, OrganizationAction.ManageRequestHistory))
        {
            throw DomainException.Forbidden();
        }

        var organizationId = tenant.RequireId();
        return unitOfWork.InTransactionAsync(
            async () =>
            {
                var count = await runs.RemoveAllAsync(ct);
                audit.Record("request_history.cleared", "organization", organizationId, count.ToString(CultureInfo.InvariantCulture));
                return count;
            },
            ct);
    }
}
