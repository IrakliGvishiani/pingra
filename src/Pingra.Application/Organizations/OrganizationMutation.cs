using Pingra.Application.Common;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Organizations;

/// <summary>
/// The frame of every change to an organization: locks its row and checks the right of the caller under that lock, so
/// a concurrent demotion or removal cannot be raced (the endpoint policies are the first check).
/// </summary>
public sealed class OrganizationMutation(
    IOrganizations organizations, ICurrentTenant tenant, ICurrentUser currentUser, ICurrentApiKey apiKey, IUnitOfWork unitOfWork)
{
    /// <summary>
    /// For changes that a member or an API key may make. A key needs a scope that allows the action
    /// (<see cref="Domain.ApiKeys.ApiKeyPermissions"/>).
    /// </summary>
    public Task<T> RunAsync<T>(OrganizationAction action, Func<Organization, Task<T>> work, CancellationToken ct) =>
        unitOfWork.InTransactionAsync(
            async () =>
            {
                var organization = await LoadAsync(ct);
                var allowed = apiKey.Caller is { } key
                    ? key.CanPerform(action)
                    : OrganizationPermissions.Can(FindActor(organization).Role, action);
                return allowed ? await work(organization) : throw DomainException.Forbidden();
            },
            ct);

    /// <summary>For changes that only members make; an API key is always refused.</summary>
    public Task<T> RunAsync<T>(
        OrganizationAction action, Func<Organization, OrganizationMember, Task<T>> work, CancellationToken ct) =>
        unitOfWork.InTransactionAsync(
            async () =>
            {
                if (apiKey.Caller is not null)
                {
                    throw DomainException.Forbidden();
                }

                var organization = await LoadAsync(ct);
                var actor = FindActor(organization);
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

    private async Task<Organization> LoadAsync(CancellationToken ct) =>
        await organizations.LoadForUpdateAsync(tenant.RequireId(), ct) ?? throw OrganizationErrors.OrganizationNotFound();

    private OrganizationMember FindActor(Organization organization) =>
        organization.FindMember(currentUser.RequireId()) ?? throw OrganizationErrors.OrganizationNotFound();
}
