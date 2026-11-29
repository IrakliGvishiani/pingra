using System.Net;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Organizations;

[Collection(AccountsCollection.Name)]
public sealed class OrganizationTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private async Task<string?> RoleOfAsync(Guid org, Guid userId) => (string?)await SqlAsync(
        "SELECT role FROM organization_members WHERE organization_id = @o AND user_id = @u", ("o", org), ("u", userId));

    private async Task<long> OwnersAsync(Guid org) => (long)(await SqlAsync(
        "SELECT count(*) FROM organization_members WHERE organization_id = @o AND role = 'Owner'", ("o", org)))!;

    [Fact]
    public async Task The_creator_becomes_owner_on_the_free_plan()
    {
        var user = await NewUserAsync();
        var slug = NewSlug();

        var created = await PostAsync(Orgs, new { name = " Acme Inc ", slug }, user);

        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal($"{Orgs}/{created.Text("id")}", created.Headers.Location!.ToString());
        Assert.Equal(("Acme Inc", slug, "Owner"), (created.Text("name"), created.Text("slug"), created.Text("role")));
        var plan = created.Json.GetProperty("plan");
        Assert.Equal("Free", plan.GetProperty("name").GetString());
        Assert.Equal(5, plan.GetProperty("maxMonitors").GetInt32());
        Assert.Equal(created.Body, (await GetAsync($"{Orgs}/{created.Text("id")}", user)).Body);
    }

    [Fact]
    public async Task Slugs_are_unique_across_tenants_and_validated()
    {
        var user = await NewUserAsync();
        var other = await NewUserAsync();
        var slug = NewSlug();
        await PostAsync(Orgs, new { name = "A", slug }, user);

        AssertProblem(await PostAsync(Orgs, new { name = "B", slug }, other), HttpStatusCode.Conflict, "slug_taken");
        AssertField(await PostAsync(Orgs, new { name = "B", slug = "Not Valid" }, other), "slug", "invalid_format");
        AssertField(await PostAsync(Orgs, new { }, other), "name", "required");

        var mine = await NewOrganizationAsync(other);
        AssertProblem(await PatchAsync($"{Orgs}/{mine}", new { slug }, other), HttpStatusCode.Conflict, "slug_taken");
    }

    [Fact]
    public async Task A_user_can_belong_to_many_organizations_and_lists_only_those()
    {
        var user = await NewUserAsync();
        var owner = await NewUserAsync();
        await NewOrganizationAsync(owner); // not the user's
        var foreign = await NewOrganizationAsync(owner);
        await AcceptAsync(await InviteAsync(foreign, owner, user.Email, "Viewer"), user);
        var own = await NewOrganizationAsync(user);

        var list = await GetAsync(Orgs, user);

        Assert.Equal(2, list.Json.GetProperty("totalCount").GetInt32());
        var roles = list.Json.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("id").GetGuid(), i => i.GetProperty("role").GetString());
        Assert.Equal("Owner", roles[own]);
        Assert.Equal("Viewer", roles[foreign]);
    }

    [Fact]
    public async Task Pagination_splits_and_validates()
    {
        var user = await NewUserAsync();
        for (var i = 0; i < 3; i++)
        {
            await NewOrganizationAsync(user);
        }

        var first = await GetAsync($"{Orgs}?page=1&pageSize=2", user);
        var second = await GetAsync($"{Orgs}?page=2&pageSize=2", user);

        Assert.Equal(["items", "page", "pageSize", "totalCount"], first.Json.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(3, first.Json.GetProperty("totalCount").GetInt32());
        var ids = new[] { first, second }
            .SelectMany(r => r.Json.GetProperty("items").EnumerateArray()).Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(3, ids.Distinct().Count());

        AssertField(await GetAsync($"{Orgs}?page=0", user), "page", "out_of_range");
        AssertField(await GetAsync($"{Orgs}?pageSize=101", user), "pageSize", "out_of_range");
        AssertProblem(await GetAsync($"{Orgs}?page=abc", user), HttpStatusCode.BadRequest, "malformed_request");
    }

    [Fact]
    public async Task Owner_updates_name_and_slug_independently()
    {
        var user = await NewUserAsync();
        var org = await NewOrganizationAsync(user);
        var before = await GetAsync($"{Orgs}/{org}", user);

        var renamed = await PatchAsync($"{Orgs}/{org}", new { name = "Renamed" }, user);

        Assert.Equal(("Renamed", before.Text("slug")), (renamed.Text("name"), renamed.Text("slug")));
    }

    [Fact]
    public async Task Deleting_removes_members_and_invitations_but_keeps_the_audit_log()
    {
        var user = await NewUserAsync();
        var org = await NewOrganizationAsync(user);
        await InviteAsync(org, user, NewEmail(), "Viewer");

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Orgs}/{org}", user)).Status);

        AssertProblem(await GetAsync($"{Orgs}/{org}", user), HttpStatusCode.NotFound, "not_found");
        foreach (var table in new[] { "organization_members", "organization_invitations" })
        {
            Assert.Equal(0L, await SqlAsync($"SELECT count(*) FROM {table} WHERE organization_id = @o", ("o", org)));
        }

        Assert.Equal(
            "organization.created,invitation.created,organization.deleted",
            await SqlAsync("SELECT string_agg(action, ',' ORDER BY created_at) FROM audit_log WHERE organization_id = @o", ("o", org)));
    }

    [Fact]
    public async Task The_last_owner_cannot_leave_or_be_demoted()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        await NewMemberAsync(org, owner, "Admin");

        AssertProblem(await DeleteAsync($"{Orgs}/{org}/members/{owner.Id}", owner), HttpStatusCode.Conflict, "last_owner");
        AssertProblem(
            await PatchAsync($"{Orgs}/{org}/members/{owner.Id}", new { role = "Viewer" }, owner), HttpStatusCode.Conflict, "last_owner");
        Assert.Equal("Owner", await RoleOfAsync(org, owner.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_owners_acting_on_each_other_at_once_leave_one_owner(bool remove)
    {
        for (var i = 0; i < 3; i++)
        {
            var a = await NewUserAsync();
            var org = await NewOrganizationAsync(a);
            var b = await NewMemberAsync(org, a, "Admin");
            Assert.Equal(HttpStatusCode.OK, (await PatchAsync($"{Orgs}/{org}/members/{b.Id}", new { role = "Owner" }, a)).Status);

            Task<ApiResponse> Act(TestUser actor, TestUser target) => remove
                ? DeleteAsync($"{Orgs}/{org}/members/{target.Id}", actor)
                : PatchAsync($"{Orgs}/{org}/members/{target.Id}", new { role = "Member" }, actor);
            await Task.WhenAll(Act(a, b), Act(b, a));

            Assert.Equal(1L, await OwnersAsync(org));
        }
    }

    [Fact]
    public async Task Ownership_transfer()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var next = await NewMemberAsync(org, owner, "Viewer");
        var path = $"{Orgs}/{org}/transfer-ownership";

        AssertProblem(await PostAsync(path, new { userId = owner.Id }, owner), HttpStatusCode.BadRequest, "invalid_transfer");
        AssertProblem(await PostAsync(path, new { userId = Guid.NewGuid() }, owner), HttpStatusCode.NotFound, "member_not_found");
        AssertField(await PostAsync(path, new { }, owner), "userId", "required");

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(path, new { userId = next.Id }, owner)).Status);

        Assert.Equal("Owner", await RoleOfAsync(org, next.Id));
        Assert.Equal("Admin", await RoleOfAsync(org, owner.Id));
        AssertProblem(await PostAsync(path, new { userId = next.Id }, owner), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task A_role_change_applies_at_once_to_an_already_issued_access_token()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var admin = await NewMemberAsync(org, owner, "Admin");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Orgs}/{org}/invitations", admin)).Status);

        await PatchAsync($"{Orgs}/{org}/members/{admin.Id}", new { role = "Viewer" }, owner);
        AssertProblem(await GetAsync($"{Orgs}/{org}/invitations", admin), HttpStatusCode.Forbidden, "forbidden");

        await DeleteAsync($"{Orgs}/{org}/members/{admin.Id}", owner);
        AssertProblem(await GetAsync($"{Orgs}/{org}", admin), HttpStatusCode.NotFound, "not_found");
    }

    [Theory]
    [InlineData("Boss")]
    [InlineData("owner")]
    [InlineData("3")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Roles_are_accepted_by_exact_name_only(string? role)
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        AssertField(await PatchAsync($"{Orgs}/{org}/members/{owner.Id}", new { role }, owner), "role", "invalid_value");
        AssertField(await PostAsync($"{Orgs}/{org}/invitations", new { email = NewEmail(), role }, owner), "role", "invalid_value");
    }

    /// <summary>docs/role-matrix.md against the real endpoints. Statuses: Owner, Admin, Member, Viewer.</summary>
    [Fact]
    public async Task Role_matrix()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var actors = new[]
        {
            owner, await NewMemberAsync(org, owner, "Admin"), await NewMemberAsync(org, owner, "Member"), await NewMemberAsync(org, owner, "Viewer"),
        };
        var root = $"{Orgs}/{org}";

        async Task Expect(string what, Func<TestUser, Task<ApiResponse>> act, params int[] statuses)
        {
            for (var i = 0; i < actors.Length; i++)
            {
                var response = await act(actors[i]);
                Assert.True(
                    (int)response.Status == statuses[i],
                    $"{what} as actor {i}: expected {statuses[i]}, got {(int)response.Status} {response.Body}");
            }
        }

        await Expect("read", u => GetAsync(root, u), 200, 200, 200, 200);
        await Expect("list members", u => GetAsync($"{root}/members", u), 200, 200, 200, 200);
        await Expect("update", u => PatchAsync(root, new { name = "Acme" }, u), 200, 403, 403, 403);
        await Expect("list invitations", u => GetAsync($"{root}/invitations", u), 200, 200, 403, 403);

        foreach (var (role, statuses) in new[]
        {
            ("Admin", new[] { 201, 403, 403, 403 }), ("Member", [201, 201, 403, 403]), ("Viewer", [201, 201, 403, 403]), ("Owner", [400, 400, 403, 403]),
        })
        {
            await Expect($"invite {role}", u => PostAsync($"{root}/invitations", new { email = NewEmail(), role }, u), statuses);
        }

        await Expect(
            "revoke invitation",
            async u =>
            {
                var invited = await PostAsync($"{root}/invitations", new { email = NewEmail(), role = "Viewer" }, owner);
                return await DeleteAsync($"{root}/invitations/{invited.Text("id")}", u);
            },
            204, 204, 403, 403);

        await Expect(
            "leave",
            async u =>
            {
                // The last Owner is the only one who may not.
                var leaver = u == owner ? owner : await NewMemberAsync(org, owner, u == actors[1] ? "Admin" : u == actors[2] ? "Member" : "Viewer");
                return await DeleteAsync($"{root}/members/me", leaver);
            },
            409, 204, 204, 204);

        await Expect("change role", u => PatchAsync($"{root}/members/{actors[3].Id}", new { role = "Viewer" }, u), 200, 403, 403, 403);

        foreach (var (role, statuses) in new[]
        {
            ("Owner", new[] { 204, 403, 403, 403 }), ("Admin", [204, 403, 403, 403]), ("Member", [204, 204, 403, 403]), ("Viewer", [204, 204, 403, 403]),
        })
        {
            await Expect(
                $"remove {role}",
                async u =>
                {
                    var target = await NewMemberAsync(org, owner, role == "Owner" ? "Admin" : role);
                    if (role == "Owner")
                    {
                        await PatchAsync($"{root}/members/{target.Id}", new { role = "Owner" }, owner);
                    }

                    return await DeleteAsync($"{root}/members/{target.Id}", u);
                },
                statuses);
        }

        var transfer = $"{root}/transfer-ownership";
        Assert.All(
            await Task.WhenAll(actors[1..].Select(u => PostAsync(transfer, new { userId = u.Id }, u))),
            r => AssertProblem(r, HttpStatusCode.Forbidden, "forbidden"));
        Assert.All(
            await Task.WhenAll(actors[1..].Select(u => DeleteAsync(root, u))),
            r => AssertProblem(r, HttpStatusCode.Forbidden, "forbidden"));
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(root, owner)).Status);
    }

    [Fact]
    public async Task Every_mutation_is_audited_without_tokens()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var member = await NewMemberAsync(org, owner, "Member");
        await PatchAsync($"{Orgs}/{org}", new { name = "New" }, owner);
        await PatchAsync($"{Orgs}/{org}/members/{member.Id}", new { role = "Admin" }, owner);
        await DeleteAsync($"{Orgs}/{org}/members/{member.Id}", owner);

        Assert.Equal(
            "organization.created,invitation.created,invitation.accepted,organization.updated,member.role_changed,member.removed",
            await SqlAsync("SELECT string_agg(action, ',' ORDER BY created_at) FROM audit_log WHERE organization_id = @o", ("o", org)));
        Assert.Equal(
            "Member -> Admin",
            await SqlAsync("SELECT details FROM audit_log WHERE organization_id = @o AND action = 'member.role_changed'", ("o", org)));
    }
}
