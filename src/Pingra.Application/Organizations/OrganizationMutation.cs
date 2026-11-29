using Pingra.Application.Common;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

/// <summary>
/// The frame of every change to an organization: locks its row and checks the role the caller has under that lock, so
/// a concurrent demotion or removal cannot be raced (the endpoint policies are the first check).
/// </summary>
public sealed class OrganizationMutation(
    IOrganizations organizations, ICurrentTenant tenant, ICurrentUser currentUser, IUnitOfWork unitOfWork)
{
    public Task<T> RunAsync<T>(
        OrganizationAction action, Func<Organization, OrganizationMember, Task<T>> work, CancellationToken ct) =>
        unitOfWork.InTransactionAsync(
            async () =>
            {
                var organization = await organizations.LoadForUpdateAsync(tenant.RequireId(), ct)
                    ?? throw OrganizationErrors.OrganizationNotFound();
                var actor = organization.FindMember(currentUser.RequireId()) ?? throw OrganizationErrors.OrganizationNotFound();
                return OrganizationPermissions.Can(actor.Role, action)
                    ? await work(organization, actor)
                    : throw DomainException.Forbidden();
            },
            ct);

    /// <summary>For changes without a result.</summary>
    public Task RunAsync(OrganizationAction action, Action<Organization, OrganizationMember> work, CancellationToken ct) =>
        RunAsync(
            action,
            (organization, actor) =>
            {
                work(organization, actor);
                return Task.FromResult(true);
            },
            ct);
}
