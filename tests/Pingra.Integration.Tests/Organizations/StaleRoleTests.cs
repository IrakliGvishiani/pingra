using System.Security.Claims;
using Microsoft.AspNetCore.Http;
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
    private async Task<string> CodeAsync(Guid org, TestUser actor, Func<IServiceProvider, Task> act)
    {
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(org, OrganizationRole.Owner);
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", actor.Id.ToString())], "test")),
        };
        return (await Assert.ThrowsAsync<DomainException>(() => act(scope.ServiceProvider))).Code;
    }

    [Fact]
    public async Task Mutations_use_the_role_found_under_the_lock()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var demoted = await NewMemberAsync(org, owner, "Viewer");
        var target = await NewMemberAsync(org, owner, "Member");
        var outsider = await NewUserAsync();

        Func<IServiceProvider, Task>[] mutations =
        [
            s => s.GetRequiredService<UpdateOrganization>().ExecuteAsync("X", null, Ct),
            s => s.GetRequiredService<DeleteOrganization>().ExecuteAsync(Ct),
            s => s.GetRequiredService<ChangeMemberRole>().ExecuteAsync(target.Id, "Viewer", Ct),
            s => s.GetRequiredService<RemoveMember>().ExecuteAsync(target.Id, Ct),
            s => s.GetRequiredService<TransferOwnership>().ExecuteAsync(target.Id, Ct),
            s => s.GetRequiredService<InviteMember>().ExecuteAsync(NewEmail(), "Viewer", Ct),
            s => s.GetRequiredService<RevokeInvitation>().ExecuteAsync(Guid.NewGuid(), Ct),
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

        Assert.Equal(ErrorCodes.Forbidden, await CodeAsync(org, admin, s => s.GetRequiredService<RemoveMember>().ExecuteAsync(promoted.Id, Ct)));
    }
}
