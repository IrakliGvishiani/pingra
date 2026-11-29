using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Auth;
using Pingra.Application.Email;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Auth;

[Collection(AccountsCollection.Name)]
public sealed class PendingAccountTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private const string Second = "Second-Change_Me-2!";

    private Task<ApiResponse> RegisterAgainAsync(string email, string password = Second) =>
        PostAsync($"{Auth}/register", new { email, password, displayName = "Second Name" });

    [Fact]
    public async Task Registering_a_pending_address_again_replaces_password_and_name_and_sends_a_fresh_link()
    {
        var email = await RegisterAsync();
        var firstLink = TokenFrom(await Emails.WaitAsync(email));

        var again = await RegisterAgainAsync(email.ToUpperInvariant());
        var fresh = await RegisterAgainAsync(NewEmail());

        Assert.Equal((fresh.Status, fresh.Body), (again.Status, again.Body));
        var secondLink = TokenFrom(await Emails.WaitAsync(email, 2));
        AssertProblem(await PostAsync($"{Auth}/confirm-email", new { token = firstLink }), HttpStatusCode.BadRequest, "invalid_token");
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync($"{Auth}/confirm-email", new { token = secondLink })).Status);

        AssertProblem(await LoginAsync(email), HttpStatusCode.Unauthorized, "invalid_credentials");
        var login = await LoginAsync(email, Second);
        Assert.Equal(HttpStatusCode.OK, login.Status);
        var me = await SendAsync(HttpMethod.Get, $"{Auth}/me", token: login.Text("accessToken"));
        Assert.Equal("Second Name", me.Text("displayName"));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM users WHERE email = @e", ("e", email)));
    }

    [Fact]
    public async Task The_old_link_dies_together_with_the_old_password()
    {
        // Not only when the next email goes out: in between, the old link would activate the new password.
        var email = await RegisterAsync();
        await Emails.WaitAsync(email);
        await RegisterAgainAsync(email);
        await Emails.WaitAsync(email, 2);

        Assert.Equal(
            1L,
            await SqlAsync(
                "SELECT count(*) FROM one_time_tokens t JOIN users u ON u.id = t.user_id WHERE u.email = @e", ("e", email)));
    }

    [Fact]
    public async Task Registering_a_confirmed_address_changes_nothing()
    {
        var user = await NewUserAsync();
        var before = await SqlAsync("SELECT u::text FROM users u WHERE id = @id", ("id", user.Id));

        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAgainAsync(user.Email)).Status);
        await Emails.WaitAsync(user.Email, 2);

        Assert.Equal(before, await SqlAsync("SELECT u::text FROM users u WHERE id = @id", ("id", user.Id)));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(user.Cookie)).Status);
    }

    [Fact]
    public async Task Confirming_while_someone_registers_again_never_activates_a_password_the_link_did_not_belong_to()
    {
        for (var i = 0; i < 8; i++)
        {
            var email = await RegisterAsync();
            var link = TokenFrom(await Emails.WaitAsync(email));

            var confirm = PostAsync($"{Auth}/confirm-email", new { token = link });
            await Task.WhenAll(confirm, RegisterAgainAsync(email));

            // Either the link won (first password, confirmed) or the registration won (link dead, still pending).
            if ((await confirm).Status == HttpStatusCode.NoContent)
            {
                Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email)).Status);
            }
            else
            {
                AssertProblem(await LoginAsync(email, Second), HttpStatusCode.Forbidden, "email_not_confirmed");
            }
        }
    }

    [Fact]
    public async Task The_old_link_is_dead_before_the_next_email_is_prepared()
    {
        var email = await RegisterAsync();
        var firstLink = TokenFrom(await Emails.WaitAsync(email));

        // The emails of this registration are never sent, as if the queue were slow.
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        await ActivatorUtilities.CreateInstance<RegisterAccount>(scope.ServiceProvider, new SilentQueue())
            .ExecuteAsync(email, Second, "Second Name", Ct);

        AssertProblem(await PostAsync($"{Auth}/confirm-email", new { token = firstLink }), HttpStatusCode.BadRequest, "invalid_token");
    }

    private sealed class SilentQueue : IEmailQueue
    {
        public void Enqueue(EmailJob job)
        {
        }
    }
}
