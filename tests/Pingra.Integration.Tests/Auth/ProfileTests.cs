using System.Net;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Auth;

[Collection(AccountsCollection.Name)]
public sealed class ProfileTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private const string New = "Another-Change_Me-3!";

    private Task<ApiResponse> ChangeAsync(
        TestUser user, string? current = Password, string? next = New, string? cookie = null) =>
        SendAsync(
            HttpMethod.Post, $"{Auth}/change-password", new { currentPassword = current, newPassword = next }, user.AccessToken, cookie);

    [Fact]
    public async Task The_display_name_can_be_changed()
    {
        var user = await NewUserAsync();

        var response = await PatchAsync($"{Auth}/me", new { displayName = "  New Name " }, user);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal("New Name", response.Text("displayName"));
        Assert.Equal(response.Body, (await GetAsync($"{Auth}/me", user)).Body);
    }

    [Theory]
    [InlineData(null, "required")]
    [InlineData("  ", "required")]
    [InlineData("a\nb", "invalid_format")]
    public async Task An_invalid_display_name_is_refused(string? name, string code)
    {
        var user = await NewUserAsync();
        AssertField(await PatchAsync($"{Auth}/me", new { displayName = name }, user), "displayName", code);
    }

    [Fact]
    public async Task Only_the_display_name_can_be_patched()
    {
        var user = await NewUserAsync();
        await PatchAsync($"{Auth}/me", new { displayName = "X", email = "evil@example.com", isPlatformAdmin = true }, user);

        var me = await GetAsync($"{Auth}/me", user);
        Assert.Equal(user.Email, me.Text("email"));
        Assert.False(me.Json.GetProperty("isPlatformAdmin").GetBoolean());
    }

    [Fact]
    public async Task Profile_endpoints_need_a_signed_in_user()
    {
        AssertProblem(await SendAsync(HttpMethod.Patch, $"{Auth}/me", new { displayName = "X" }), HttpStatusCode.Unauthorized, "unauthorized");
        AssertProblem(await PostAsync($"{Auth}/change-password", new { }), HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task Changing_the_password_keeps_this_session_and_ends_the_others()
    {
        var user = await NewUserAsync();
        var other = await SignInAsync(user.Email);

        Assert.Equal(HttpStatusCode.NoContent, (await ChangeAsync(user, cookie: user.Cookie)).Status);

        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(user.Cookie)).Status);
        AssertProblem(await RefreshAsync(other.Cookie), HttpStatusCode.Unauthorized, "invalid_refresh_token");
        AssertProblem(await LoginAsync(user.Email), HttpStatusCode.Unauthorized, "invalid_credentials");
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(user.Email, New)).Status);
    }

    [Fact]
    public async Task The_session_is_kept_when_another_tab_just_rotated_its_cookie()
    {
        var user = await NewUserAsync();
        var rotated = (await RefreshAsync(user.Cookie)).Cookie;

        Assert.Equal(HttpStatusCode.NoContent, (await ChangeAsync(user, cookie: user.Cookie)).Status);

        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(rotated)).Status);
    }

    [Fact]
    public async Task Without_a_cookie_or_with_the_cookie_of_someone_else_every_session_ends()
    {
        var stranger = await NewUserAsync();
        foreach (var cookie in new[] { null, "unknown", stranger.Cookie })
        {
            var user = await NewUserAsync();
            Assert.Equal(HttpStatusCode.NoContent, (await ChangeAsync(user, cookie: cookie)).Status);
            AssertProblem(await RefreshAsync(user.Cookie), HttpStatusCode.Unauthorized, "invalid_refresh_token");
        }

        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(stranger.Cookie)).Status);
    }

    [Fact]
    public async Task A_wrong_current_password_has_a_stable_code_and_changes_nothing()
    {
        var user = await NewUserAsync();
        var other = await SignInAsync(user.Email);

        AssertProblem(await ChangeAsync(user, "wrong", cookie: user.Cookie), HttpStatusCode.BadRequest, "wrong_current_password");

        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(other.Cookie)).Status);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(user.Email)).Status);
    }

    [Fact]
    public async Task Guessing_the_current_password_leads_to_the_lockout()
    {
        var user = await NewUserAsync();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ChangeAsync(user, "wrong")));

        // Even the right password is refused now, with the same answer.
        AssertProblem(await ChangeAsync(user), HttpStatusCode.BadRequest, "wrong_current_password");
        AssertProblem(await LoginAsync(user.Email), HttpStatusCode.Unauthorized, "invalid_credentials");
    }

    [Fact]
    public async Task The_policy_applies_and_is_checked_before_the_current_password_is_tried()
    {
        var user = await NewUserAsync();
        AssertField(await ChangeAsync(user, "wrong", "short"), "newPassword", "password_too_short");
        AssertField(await ChangeAsync(user, null), "currentPassword", "required");
        Assert.Equal(0, await SqlAsync("SELECT access_failed_count FROM users WHERE id = @id", ("id", user.Id)));
    }

    [Fact]
    public async Task An_outstanding_reset_link_dies_with_the_old_password()
    {
        var user = await NewUserAsync();
        await PostAsync($"{Auth}/forgot-password", new { email = user.Email });
        var token = TokenFrom(await Emails.WaitAsync(user.Email, 2));

        await ChangeAsync(user);

        AssertProblem(
            await PostAsync($"{Auth}/reset-password", new { token, newPassword = Password }), HttpStatusCode.BadRequest, "invalid_token");
    }
}
