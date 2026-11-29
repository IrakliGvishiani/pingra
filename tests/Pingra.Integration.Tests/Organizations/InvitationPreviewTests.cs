using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Organizations;

[Collection(AccountsCollection.Name)]
public sealed class InvitationPreviewTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private Task<ApiResponse> PreviewAsync(string? token, TestUser? user = null) =>
        GetAsync("/api/v1/invitations/preview" + (token is null ? "" : $"?token={token}"), user);

    [Fact]
    public async Task The_holder_of_the_token_sees_organization_role_masked_email_and_status_only()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var email = NewEmail();
        var token = await InviteAsync(org, owner, email, "Admin");

        var preview = await PreviewAsync(token);

        Assert.Equal(HttpStatusCode.OK, preview.Status);
        Assert.Equal(["email", "organizationName", "role", "status"], preview.Json.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(("Acme", "Admin", "u***@example.com", "Pending"),
            (preview.Text("organizationName"), preview.Text("role"), preview.Text("email"), preview.Text("status")));
        Assert.DoesNotContain(email, preview.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(org.ToString(), preview.Body, StringComparison.Ordinal);
        Assert.True(preview.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task The_answer_does_not_depend_on_who_is_signed_in()
    {
        var owner = await NewUserAsync();
        var invitee = await NewUserAsync();
        var stranger = await NewUserAsync();
        var token = await InviteAsync(await NewOrganizationAsync(owner), owner, invitee.Email, "Viewer");
        var anonymous = await PreviewAsync(token);

        foreach (var user in new[] { owner, invitee, stranger })
        {
            Assert.Equal(anonymous.Body, (await PreviewAsync(token, user)).Body);
        }
    }

    [Fact]
    public async Task Unknown_missing_and_foreign_tokens_answer_the_same_404()
    {
        var owner = await NewUserAsync();
        var invitee = await NewUserAsync();
        await InviteAsync(await NewOrganizationAsync(owner), owner, invitee.Email, "Viewer");

        // Signed in as the invitee: the own invitations are visible outside a tenant, but only the token counts here.
        foreach (var user in new[] { null, invitee })
        {
            foreach (var token in new[] { null, "", "unknown" })
            {
                var response = await PreviewAsync(token, user);
                AssertProblem(response, HttpStatusCode.NotFound, "invitation_not_found");
            }
        }
    }

    [Fact]
    public async Task The_status_follows_the_invitation()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var invitee = await NewUserAsync();

        var accepted = await InviteAsync(org, owner, invitee.Email, "Viewer");
        await AcceptAsync(accepted, invitee);
        Assert.Equal("Accepted", (await PreviewAsync(accepted)).Text("status"));

        var revoked = await InviteAsync(org, owner, NewEmail(), "Viewer");
        var id = (await GetAsync($"{Orgs}/{org}/invitations", owner)).Json.GetProperty("items")[0].GetProperty("id").GetGuid();
        await DeleteAsync($"{Orgs}/{org}/invitations/{id}", owner);
        Assert.Equal("Revoked", (await PreviewAsync(revoked)).Text("status"));

        var expired = await InviteAsync(org, owner, NewEmail(), "Viewer");
        Advance(TimeSpan.FromDays(7).TotalSeconds + 1);
        Assert.Equal("Expired", (await PreviewAsync(expired)).Text("status"));
    }

    [Fact]
    public async Task Each_token_shows_its_own_organization()
    {
        var owner = await NewUserAsync();
        var email = NewEmail();
        var first = (await PostAsync(Orgs, new { name = "First", slug = NewSlug() }, owner)).Json.GetProperty("id").GetGuid();
        var second = (await PostAsync(Orgs, new { name = "Second", slug = NewSlug() }, owner)).Json.GetProperty("id").GetGuid();
        var one = await InviteAsync(first, owner, email, "Viewer");
        var two = await InviteAsync(second, owner, email, "Member");

        Assert.Equal("First", (await PreviewAsync(one)).Text("organizationName"));
        Assert.Equal("Second", (await PreviewAsync(two)).Text("organizationName"));
    }

    [Fact]
    public async Task A_preview_does_not_use_the_invitation_up_or_authorize_anything_else()
    {
        var owner = await NewUserAsync();
        var invitee = await NewUserAsync();
        var stranger = await NewUserAsync();
        var token = await InviteAsync(await NewOrganizationAsync(owner), owner, invitee.Email, "Viewer");
        await PreviewAsync(token, stranger);

        AssertProblem(await AcceptAsync(token, stranger), HttpStatusCode.NotFound, "invitation_not_found");
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(token, invitee)).Status);
    }

    [Fact]
    public async Task A_presented_token_opens_exactly_one_invitation_and_its_organization()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var token = await InviteAsync(org, owner, NewEmail(), "Viewer");
        await InviteAsync(org, owner, NewEmail(), "Viewer");
        await InviteAsync(await NewOrganizationAsync(owner), owner, NewEmail(), "Viewer");

        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        var hash = scope.ServiceProvider.GetRequiredService<ITokenGenerator>().Hash(token);
        scope.ServiceProvider.GetRequiredService<IPresentedInvitation>().Present(hash);
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();

        Assert.Equal([hash], await db.OrganizationInvitations.Select(i => i.TokenHash).ToListAsync(Ct));
        Assert.Equal([org], await db.Organizations.Select(o => o.Id).ToListAsync(Ct));
        Assert.False(await db.OrganizationMembers.AnyAsync(Ct));
        Assert.False(await db.AuditLog.AnyAsync(Ct));
    }

    [Fact]
    public async Task The_invitee_sees_the_invitation_of_the_token_also_when_there_are_several_from_one_organization()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var invitee = await NewUserAsync();
        var first = await InviteAsync(org, owner, invitee.Email, "Viewer");
        var id = (await GetAsync($"{Orgs}/{org}/invitations", owner)).Json.GetProperty("items")[0].GetProperty("id").GetGuid();
        await DeleteAsync($"{Orgs}/{org}/invitations/{id}", owner);
        var second = await InviteAsync(org, owner, invitee.Email, "Admin");

        Assert.Equal(("Viewer", "Revoked"), await Seen(first));
        Assert.Equal(("Admin", "Pending"), await Seen(second));

        async Task<(string Role, string Status)> Seen(string token)
        {
            var preview = await PreviewAsync(token, invitee);
            return (preview.Text("role"), preview.Text("status"));
        }
    }
}
