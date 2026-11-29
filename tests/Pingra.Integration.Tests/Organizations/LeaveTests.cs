using System.Net;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Organizations;

[Collection(AccountsCollection.Name)]
public sealed class LeaveTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private Task<ApiResponse> LeaveAsync(Guid org, TestUser user) => DeleteAsync($"{Orgs}/{org}/members/me", user);

    [Theory]
    [InlineData("Admin")]
    [InlineData("Member")]
    [InlineData("Viewer")]
    public async Task Every_role_can_leave(string role)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var user = await NewMemberAsync(org, owner, role);

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(org, user)).Status);

        AssertProblem(await GetAsync($"{Orgs}/{org}", user), HttpStatusCode.NotFound, "not_found");
        AssertProblem(await LeaveAsync(org, user), HttpStatusCode.NotFound, "not_found");
        Assert.Equal(
            user.Id.ToString(),
            await SqlAsync("SELECT entity_id FROM audit_log WHERE organization_id = @o AND action = 'member.left'", ("o", org)));
        var members = await GetAsync($"{Orgs}/{org}/members", owner);
        Assert.Equal(1, members.Json.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task The_last_owner_cannot_leave_but_one_of_two_can()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var second = await NewMemberAsync(org, owner, "Admin");
        AssertProblem(await LeaveAsync(org, owner), HttpStatusCode.Conflict, "last_owner");

        await PatchAsync($"{Orgs}/{org}/members/{second.Id}", new { role = "Owner" }, owner);
        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(org, owner)).Status);
        AssertProblem(await LeaveAsync(org, second), HttpStatusCode.Conflict, "last_owner");
    }

    [Fact]
    public async Task Two_owners_leaving_at_once_leave_one_owner()
    {
        for (var i = 0; i < 4; i++)
        {
            var a = await NewUserAsync();
            var org = await NewOrganizationAsync(a);
            var b = await NewMemberAsync(org, a, "Admin");
            await PatchAsync($"{Orgs}/{org}/members/{b.Id}", new { role = "Owner" }, a);

            var results = await Task.WhenAll(LeaveAsync(org, a), LeaveAsync(org, b));

            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], results.Select(r => r.Status).Order());
        }
    }

    [Fact]
    public async Task Leaving_one_organization_keeps_the_others()
    {
        var owner = await NewUserAsync();
        var first = await NewOrganizationAsync(owner);
        var second = await NewOrganizationAsync(owner);
        var user = await NewMemberAsync(first, owner, "Viewer");
        await AcceptAsync(await InviteAsync(second, owner, user.Email, "Member"), user);

        await LeaveAsync(first, user);

        Assert.Equal("Member", (await GetAsync($"{Orgs}/{second}", user)).Text("role"));
    }

    [Fact]
    public async Task A_former_member_can_be_invited_again()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var user = await NewMemberAsync(org, owner, "Viewer");
        await LeaveAsync(org, user);

        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(await InviteAsync(org, owner, user.Email, "Member"), user)).Status);
    }
}
