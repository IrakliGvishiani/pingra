using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Organizations;

/// <summary>
/// The endpoint policy passed while the caller was still Owner, and then the caller was demoted or removed before
/// the use case took the lock. The use case must decide by the current role.
/// </summary>
[Collection(AccountsCollection.Name)]
public sealed class StaleRoleTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private sealed record StubUser(Guid? Id, string? NormalizedEmail) : ICurrentUser;

    private async Task<string> CodeAsync(Guid org, TestUser actor, Func<OrganizationService, Task> act)
    {
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(org, OrganizationRole.Owner);
        var service = ActivatorUtilities.CreateInstance<OrganizationService>(scope.ServiceProvider, new StubUser(actor.Id, null));
        return (await Assert.ThrowsAsync<DomainException>(() => act(service))).Code;
    }

    [Fact]
    public async Task Mutations_use_the_role_found_under_the_lock()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var demoted = await NewMemberAsync(org, owner, "Viewer");
        var target = await NewMemberAsync(org, owner, "Member");
        var outsider = await NewUserAsync();

        Func<OrganizationService, Task>[] mutations =
        [
            s => s.UpdateAsync("X", null, Ct),
            s => s.DeleteAsync(Ct),
            s => s.ChangeRoleAsync(target.Id, "Viewer", Ct),
            s => s.RemoveMemberAsync(target.Id, Ct),
            s => s.TransferOwnershipAsync(target.Id, Ct),
            s => s.InviteAsync(NewEmail(), "Viewer", Ct),
            s => s.RevokeInvitationAsync(Guid.NewGuid(), Ct),
        ];
        foreach (var mutation in mutations)
        {
            Assert.Equal(ErrorCodes.Forbidden, await CodeAsync(org, demoted, mutation));
            Assert.Equal(ErrorCodes.NotFound, await CodeAsync(org, outsider, mutation));
        }
    }

    [Fact]
    public async Task A_target_promoted_meanwhile_cannot_be_removed_by_an_admin()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var admin = await NewMemberAsync(org, owner, "Admin");
        var promoted = await NewMemberAsync(org, owner, "Admin");

        Assert.Equal(ErrorCodes.Forbidden, await CodeAsync(org, admin, s => s.RemoveMemberAsync(promoted.Id, Ct)));
    }
}
