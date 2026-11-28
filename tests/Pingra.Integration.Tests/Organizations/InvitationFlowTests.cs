using System.Net;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Organizations;

[Collection(AccountsCollection.Name)]
public sealed class InvitationFlowTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    [Fact]
    public async Task Invite_and_accept()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var invitee = await NewUserAsync();

        var created = await PostAsync($"{Orgs}/{org}/invitations", new { email = invitee.Email.ToUpperInvariant(), role = "Member" }, owner);
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal(("Member", "Pending"), (created.Text("role"), created.Text("status")));
        Assert.DoesNotContain("token", created.Body, StringComparison.OrdinalIgnoreCase);

        var mail = await Emails.WaitAsync(invitee.Email, 2);
        Assert.Contains("Acme", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("http://localhost:4200/invitations/accept#token=", mail.TextBody, StringComparison.Ordinal);

        var accepted = await AcceptAsync(TokenFrom(mail), invitee);

        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal((org, "Member"), (accepted.Json.GetProperty("id").GetGuid(), accepted.Text("role")));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Orgs}/{org}", invitee)).Status);
        AssertProblem(await AcceptAsync(TokenFrom(mail), invitee), HttpStatusCode.Conflict, "invitation_already_accepted");
    }

    [Fact]
    public async Task Only_the_invited_address_can_accept_and_must_be_signed_in()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var invitee = await NewUserAsync();
        var other = await NewUserAsync();
        var token = await InviteAsync(org, owner, invitee.Email, "Admin");

        AssertProblem(
            await PostAsync("/api/v1/invitations/accept", new { token }), HttpStatusCode.Unauthorized, "unauthorized");
        var foreign = await AcceptAsync(token, other);
        var unknown = await AcceptAsync("unknown", other);
        AssertProblem(foreign, HttpStatusCode.NotFound, "invitation_not_found");
        Assert.Equal(unknown.Text("detail"), foreign.Text("detail"));
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(token, invitee)).Status);
    }

    [Fact]
    public async Task Someone_without_an_account_registers_with_the_invited_address_and_accepts()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var email = NewEmail();
        var token = await InviteAsync(org, owner, email, "Viewer");

        await RegisterAsync(email);
        await PostAsync($"{Auth}/confirm-email", new { token = TokenFrom(await Emails.WaitAsync(email, 2)) });
        var user = await SignInAsync(email);

        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(token, user)).Status);
    }

    [Fact]
    public async Task A_revoked_invitation_cannot_be_accepted_and_is_no_longer_listed()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var invitee = await NewUserAsync();
        var token = await InviteAsync(org, owner, invitee.Email, "Member");
        var list = await GetAsync($"{Orgs}/{org}/invitations", owner);
        var id = list.Json.GetProperty("items")[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{Orgs}/{org}/invitations/{id}", owner)).Status);

        AssertProblem(await AcceptAsync(token, invitee), HttpStatusCode.Conflict, "invitation_revoked");
        AssertProblem(await DeleteAsync($"{Orgs}/{org}/invitations/{id}", owner), HttpStatusCode.Conflict, "invitation_revoked");
        Assert.Equal(0, (await GetAsync($"{Orgs}/{org}/invitations", owner)).Json.GetProperty("totalCount").GetInt32());
        await InviteAsync(org, owner, invitee.Email, "Member"); // can be invited again
    }

    [Fact]
    public async Task An_expired_invitation_is_refused_and_can_be_replaced()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var invitee = await NewUserAsync();
        var token = await InviteAsync(org, owner, invitee.Email, "Member");
        await SqlAsync("UPDATE organization_invitations SET expires_at = now() - interval '1 second' WHERE organization_id = @o", ("o", org));

        AssertProblem(await AcceptAsync(token, invitee), HttpStatusCode.Conflict, "invitation_expired");
        var list = await GetAsync($"{Orgs}/{org}/invitations", owner);
        Assert.Equal("Expired", list.Json.GetProperty("items")[0].GetProperty("status").GetString());

        var replacement = await InviteAsync(org, owner, invitee.Email, "Viewer");
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(replacement, invitee)).Status);
    }

    [Fact]
    public async Task Duplicates_and_members_are_refused()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var member = await NewMemberAsync(org, owner, "Member");
        var email = NewEmail();
        await InviteAsync(org, owner, email, "Viewer");

        var path = $"{Orgs}/{org}/invitations";
        AssertProblem(
            await PostAsync(path, new { email = email.ToUpperInvariant(), role = "Viewer" }, owner), HttpStatusCode.Conflict, "invitation_already_pending");
        AssertProblem(await PostAsync(path, new { email = member.Email, role = "Viewer" }, owner), HttpStatusCode.Conflict, "already_member");
        AssertField(await PostAsync(path, new { email = "nope", role = "Viewer" }, owner), "email", "invalid_format");
    }

    [Fact]
    public async Task Parallel_accepts_add_one_member()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var invitee = await NewUserAsync();
        var token = await InviteAsync(org, owner, invitee.Email, "Member");

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => AcceptAsync(token, invitee)));

        Assert.Single(responses, r => r.Status == HttpStatusCode.OK);
        Assert.Equal(4, responses.Count(r => r.Status == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Accept_and_revoke_racing_have_exactly_one_winner()
    {
        for (var i = 0; i < 5; i++)
        {
            var owner = await NewUserAsync();
            var org = await NewOrganizationAsync(owner);
            var invitee = await NewUserAsync();
            var token = await InviteAsync(org, owner, invitee.Email, "Member");
            var id = await SqlAsync("SELECT id FROM organization_invitations WHERE organization_id = @o", ("o", org));

            var accept = AcceptAsync(token, invitee);
            var revoke = DeleteAsync($"{Orgs}/{org}/invitations/{id}", owner);
            await Task.WhenAll(accept, revoke);

            var accepted = (await accept).Status == HttpStatusCode.OK;
            Assert.Equal(accepted ? HttpStatusCode.Conflict : HttpStatusCode.NoContent, (await revoke).Status);
            Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await GetAsync($"{Orgs}/{org}", invitee)).Status);
        }
    }

    [Fact]
    public async Task Html_in_an_organization_name_is_encoded_in_the_email()
    {
        var owner = await NewUserAsync();
        var created = await PostAsync(Orgs, new { name = "<img src=x>", slug = NewSlug() }, owner);
        var email = NewEmail();
        await InviteAsync(created.Json.GetProperty("id").GetGuid(), owner, email, "Viewer");

        var mail = await Emails.WaitAsync(email);

        Assert.DoesNotContain("<img", mail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x&gt;", mail.HtmlBody, StringComparison.Ordinal);
    }
}
