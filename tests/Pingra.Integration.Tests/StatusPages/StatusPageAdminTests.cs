using System.Net;
using System.Text.Json;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.StatusPages;

[Collection(AccountsCollection.Name)]
public sealed class StatusPageAdminTests(AccountsFixture fixture) : StatusPagesTest(fixture)
{
    private async Task<(TestUser Owner, Guid Org, string Monitor)> SeedAsync()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        return (owner, org, Id(await CreateAsync(org, owner, Valid("Billing backend"))));
    }

    [Fact]
    public async Task An_owner_creates_changes_publishes_and_deletes_a_page()
    {
        var (owner, org, monitor) = await SeedAsync();
        var slug = NewPageSlug();

        var created = await PostAsync(Pages(org), Body(slug, [(monitor, "Billing")]), owner);

        Assert.Equal(HttpStatusCode.Created, created.Status);
        var page = created.Text("id");
        Assert.Equal($"/api/v1/organizations/{org}/status-pages/{page}", created.Headers.Location!.ToString());
        Assert.Equal(
            "description,id,isPublished,monitors,noIndex,publishedAt,slug,title,updatedAt",
            string.Join(',', created.Json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)));
        Assert.Equal((slug, "Acme status", false), (created.Text("slug"), created.Text("title"), created.Json.GetProperty("isPublished").GetBoolean()));
        var shown = Assert.Single(created.Json.GetProperty("monitors").EnumerateArray());
        Assert.Equal((monitor, "Billing", "Billing backend"), (shown.GetProperty("monitorId").GetString(), shown.GetProperty("displayName").GetString(), shown.GetProperty("monitorName").GetString()));

        var changed = await PutAsync($"{Pages(org)}/{page}", Body(slug + "-x", [(monitor, "Payments")], title: "Status", description: null, noIndex: true), owner);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        Assert.Equal((slug + "-x", "Status", JsonValueKind.Null, true), (changed.Text("slug"), changed.Text("title"), changed.Json.GetProperty("description").ValueKind, changed.Json.GetProperty("noIndex").GetBoolean()));

        var published = await PostAsync($"{Pages(org)}/{page}/publish", null, owner);
        Assert.True(published.Json.GetProperty("isPublished").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, published.Json.GetProperty("publishedAt").ValueKind);

        var list = await GetAsync(Pages(org), owner);
        Assert.Equal([slug + "-x"], list.Json.EnumerateArray().Select(p => p.GetProperty("slug").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Pages(org)}/{page}", owner)).Status);
        AssertProblem(await GetAsync($"{Pages(org)}/{page}", owner), HttpStatusCode.NotFound, "status_page_not_found");
        var audit = (string?)await SqlAsync(
            "SELECT string_agg(action, ';' ORDER BY created_at, id) FROM audit_log WHERE organization_id = @o AND entity = 'status_page'", ("o", org));
        Assert.Equal("status_page.created;status_page.updated;status_page.published;status_page.deleted", audit);
    }

    [Theory]
    [InlineData("Admin", true)]
    [InlineData("Member", false)]
    [InlineData("Viewer", false)]
    public async Task Owners_and_admins_manage_pages_members_and_viewers_only_read(string role, bool manages)
    {
        var (owner, org, monitor) = await SeedAsync();
        var page = await CreatePageAsync(org, owner, Body(NewPageSlug(), [(monitor, "Billing")]));
        var user = await NewMemberAsync(org, owner, role);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(Pages(org), user)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Pages(org)}/{page}", user)).Status);
        var attempts = new[]
        {
            await PostAsync(Pages(org), Body(NewPageSlug(), [(monitor, "Billing")]), user),
            await PutAsync($"{Pages(org)}/{page}", Body(NewPageSlug(), [(monitor, "Billing")]), user),
            await PostAsync($"{Pages(org)}/{page}/publish", null, user),
            await PostAsync($"{Pages(org)}/{page}/unpublish", null, user),
        };
        if (manages)
        {
            // The plan of the organization (Free) allows one page, so the creation is refused for that reason.
            AssertProblem(attempts[0], HttpStatusCode.Forbidden, "plan_limit_reached");
            Assert.All(attempts.Skip(1), a => Assert.Equal(HttpStatusCode.OK, a.Status));
        }
        else
        {
            Assert.All(attempts, a => AssertProblem(a, HttpStatusCode.Forbidden, "forbidden"));
            AssertProblem(await DeleteAsync($"{Pages(org)}/{page}", user), HttpStatusCode.Forbidden, "forbidden");
        }
    }

    [Fact]
    public async Task Slugs_are_unique_across_organizations_and_reserved_names_are_refused()
    {
        var (owner, org, monitor) = await SeedAsync();
        var (other, otherOrg, otherMonitor) = await SeedAsync();
        var slug = NewPageSlug();
        await CreatePageAsync(org, owner, Body(slug, [(monitor, "Billing")]));

        AssertProblem(await PostAsync(Pages(otherOrg), Body(slug, [(otherMonitor, "Billing")]), other), HttpStatusCode.Conflict, "slug_taken");
        AssertField(await PostAsync(Pages(otherOrg), Body("status", [(otherMonitor, "Billing")]), other), "slug", "reserved");
        AssertField(await PostAsync(Pages(otherOrg), Body("Not A Slug", [(otherMonitor, "Billing")]), other), "slug", "invalid_format");
    }

    [Fact]
    public async Task The_plan_limits_the_number_of_pages()
    {
        var (owner, org, monitor) = await SeedAsync();
        await CreatePageAsync(org, owner, Body(NewPageSlug(), [(monitor, "Billing")]));
        AssertProblem(await PostAsync(Pages(org), Body(NewPageSlug(), [(monitor, "Billing")]), owner), HttpStatusCode.Forbidden, "plan_limit_reached");
        await UseProPlanAsync(org);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(Pages(org), Body(NewPageSlug(), [(monitor, "Billing")]), owner)).Status);
    }

    [Fact]
    public async Task A_page_without_monitors_can_be_saved_but_not_published()
    {
        var (owner, org, _) = await SeedAsync();
        var page = await CreatePageAsync(org, owner, Body(NewPageSlug(), []));
        AssertProblem(await PostAsync($"{Pages(org)}/{page}/publish", null, owner), HttpStatusCode.Conflict, "status_page_empty");
    }

    [Fact]
    public async Task Public_names_are_required_and_monitors_must_belong_to_the_organization()
    {
        var (owner, org, monitor) = await SeedAsync();
        AssertField(await PostAsync(Pages(org), Body(NewPageSlug(), [(monitor, " ")]), owner), "monitors[0].displayName", "required");
        AssertField(await PostAsync(Pages(org), Body(NewPageSlug(), [(Guid.NewGuid().ToString(), "Ghost")]), owner), "monitors[0].monitorId", "invalid_value");
        AssertField(await PostAsync(Pages(org), Body(NewPageSlug(), [(monitor, "A"), (monitor, "B")]), owner), "monitors[1].monitorId", "duplicate_name");
        AssertField(await PostAsync(Pages(org), Body(NewPageSlug(), [(monitor, "Billing")], title: ""), owner), "title", "required");
    }

    [Fact]
    public async Task Pages_of_another_organization_do_not_exist()
    {
        var (owner, org, monitor) = await SeedAsync();
        var page = await CreatePageAsync(org, owner, Body(NewPageSlug(), [(monitor, "Billing")]));
        var (other, otherOrg, otherMonitor) = await SeedAsync();

        AssertProblem(await GetAsync($"{Pages(otherOrg)}/{page}", other), HttpStatusCode.NotFound, "status_page_not_found");
        AssertProblem(await PutAsync($"{Pages(otherOrg)}/{page}", Body(NewPageSlug(), [(otherMonitor, "X")]), other), HttpStatusCode.NotFound, "status_page_not_found");
        AssertProblem(await PostAsync($"{Pages(otherOrg)}/{page}/publish", null, other), HttpStatusCode.NotFound, "status_page_not_found");
        AssertProblem(await DeleteAsync($"{Pages(otherOrg)}/{page}", other), HttpStatusCode.NotFound, "status_page_not_found");
        Assert.Empty((await GetAsync(Pages(otherOrg), other)).Json.EnumerateArray());
        AssertProblem(await GetAsync($"{Pages(org)}/{page}", other), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task A_deleted_monitor_leaves_the_page()
    {
        var (owner, org, monitor) = await SeedAsync();
        var second = Id(await CreateAsync(org, owner, Valid("Website")));
        var page = await CreatePageAsync(org, owner, Body(NewPageSlug(), [(monitor, "Billing"), (second, "Web")]));
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Root(org)}/{second}", owner)).Status);
        var shown = (await GetAsync($"{Pages(org)}/{page}", owner)).Json.GetProperty("monitors").EnumerateArray();
        Assert.Equal(["Billing"], shown.Select(m => m.GetProperty("displayName").GetString()));
    }
}
