using Pingra.Application.Common;
using Pingra.Domain.Auditing;
using Pingra.Domain.Common;

namespace Pingra.Application.Organizations;

/// <summary>Any member may leave. The organization refuses it for the last Owner.</summary>
public sealed class LeaveOrganization(
    IOrganizationStore store, ICurrentTenant tenant, ICurrentUser currentUser, IUnitOfWork unitOfWork, TimeProvider timeProvider)
{
    public Task ExecuteAsync(CancellationToken ct)
    {
        var organizationId = tenant.OrganizationId ?? throw new InvalidOperationException("No tenant selected.");
        var userId = currentUser.Id ?? throw new InvalidOperationException("No authenticated user.");

        return unitOfWork.InTransactionAsync(
            async () =>
            {
                var organization = await store.LoadForUpdateAsync(organizationId, ct);
                if (organization?.FindMember(userId) is null)
                {
                    throw DomainException.NotFound(ErrorCodes.NotFound, "Not found.");
                }

                organization.RemoveMember(userId);
                store.Add(AuditLogEntry.Create(userId, "member.left", "member", userId, null, timeProvider.GetUtcNow()));
                return true;
            },
            ct);
    }
}
