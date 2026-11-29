using System.Net;
using System.Text;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Auth;

[Collection(AccountsCollection.Name)]
public sealed class RefreshTokenFlowTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    private async Task<string> RotateAsync(string cookie)
    {
        var response = await RefreshAsync(cookie);
        Assert.True(response.Status == HttpStatusCode.OK, response.Body);
        return response.Cookie;
    }

    private async Task AssertRejectedAsync(string? cookie)
    {
        var response = await RefreshAsync(cookie);
        AssertProblem(response, HttpStatusCode.Unauthorized, "invalid_refresh_token");
        Assert.Null(response.SetCookie);
    }

    [Fact]
    public async Task Cookie_attributes()
    {
        var user = await NewUserAsync();
        var login = await LoginAsync(user.Email);
        var refresh = await RefreshAsync(login.Cookie);

        foreach (var header in new[] { login.SetCookie!, refresh.SetCookie! })
        {
            var parts = header.Split(';', StringSplitOptions.TrimEntries).Select(p => p.ToLowerInvariant()).ToList();
            Assert.StartsWith("pingra_rt=", parts[0], StringComparison.Ordinal);
            Assert.Contains("httponly", parts);
            Assert.Contains("secure", parts);
            Assert.Contains("samesite=strict", parts);
            Assert.Contains("path=/api/v1/auth", parts);
            Assert.DoesNotContain(parts, p => p.StartsWith("domain", StringComparison.Ordinal));
            var expires = DateTimeOffset.Parse(
                parts.Single(p => p.StartsWith("expires=", StringComparison.Ordinal))[8..], System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromDays(13.9), TimeSpan.FromDays(14.1));
        }

        Assert.DoesNotContain(login.Cookie, login.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_use_rotates()
    {
        var user = await NewUserAsync();
        var seen = new HashSet<string> { user.Cookie };
        var current = user.Cookie;
        for (var i = 0; i < 5; i++)
        {
            current = await RotateAsync(current);
            Assert.True(seen.Add(current));
        }
    }

    [Fact]
    public async Task Rotation_is_recorded()
    {
        var user = await NewUserAsync();
        await RotateAsync(user.Cookie);

        var linked = await SqlAsync(
            """
            SELECT count(*) FROM refresh_tokens a JOIN refresh_tokens b ON a.replaced_by = b.id
            WHERE a.user_id = @u AND a.family_id = b.family_id AND a.used_at IS NOT NULL AND b.used_at IS NULL
              AND a.expires_at = a.created_at + interval '14 days'
            """,
            ("u", user.Id));
        Assert.Equal(1L, linked);
    }

    [Fact]
    public async Task Reuse_after_the_grace_window_revokes_the_whole_family_but_no_other_session()
    {
        var user = await NewUserAsync();
        var other = await SignInAsync(user.Email);
        var second = await RotateAsync(user.Cookie);
        Advance(11);

        await AssertRejectedAsync(user.Cookie);

        await AssertRejectedAsync(second);
        await RotateAsync(other.Cookie);
    }

    [Fact]
    public async Task Reuse_of_an_older_token_is_detected_even_within_the_grace_window()
    {
        var user = await NewUserAsync();
        var second = await RotateAsync(user.Cookie);
        var third = await RotateAsync(second);

        await AssertRejectedAsync(user.Cookie);
        await AssertRejectedAsync(third);
    }

    [Fact]
    public async Task Within_the_grace_window_the_previous_token_gives_a_new_token_of_the_same_family()
    {
        var user = await NewUserAsync();
        var first = await RotateAsync(user.Cookie);
        Advance(8);

        var second = await RotateAsync(user.Cookie);

        Assert.NotEqual(first, second);
        Assert.Equal(1L, await SqlAsync("SELECT count(DISTINCT family_id) FROM refresh_tokens WHERE user_id = @u", ("u", user.Id)));
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM refresh_tokens WHERE user_id = @u AND revoked_at IS NOT NULL", ("u", user.Id)));
        await RotateAsync(second);
    }

    [Fact]
    public async Task Two_tabs_refreshing_at_the_same_moment_both_succeed()
    {
        var user = await NewUserAsync();
        for (var round = 0; round < 10; round++)
        {
            var tabs = await Task.WhenAll(RefreshAsync(user.Cookie), RefreshAsync(user.Cookie));
            Assert.All(tabs, t => Assert.Equal(HttpStatusCode.OK, t.Status));
            Assert.NotEqual(tabs[0].Cookie, tabs[1].Cookie);

            // The browser keeps the cookie that arrived last.
            user = user with { Cookie = tabs[round % 2].Cookie };
        }

        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM refresh_tokens WHERE user_id = @u AND revoked_at IS NOT NULL", ("u", user.Id)));
    }

    [Fact]
    public async Task A_token_stolen_in_the_grace_window_is_detected_when_both_branches_stay_in_use()
    {
        var user = await NewUserAsync();
        var victim = await RotateAsync(user.Cookie);
        var thief = await RotateAsync(user.Cookie);
        Advance(11);
        victim = await RotateAsync(victim);
        Advance(11);

        await AssertRejectedAsync(thief);
        await AssertRejectedAsync(victim);
    }

    [Fact]
    public async Task Expired_missing_and_unknown_tokens_are_rejected()
    {
        var user = await NewUserAsync();
        await AssertRejectedAsync(null);
        await AssertRejectedAsync("unknown");
        Advance(TimeSpan.FromDays(14).TotalSeconds + 1);
        await AssertRejectedAsync(user.Cookie);
    }

    [Fact]
    public async Task A_session_ends_30_days_after_login_however_often_it_is_refreshed()
    {
        var user = await NewUserAsync();
        var cookie = user.Cookie;
        for (var day = 0; day < 29; day += 10)
        {
            Advance(TimeSpan.FromDays(10).TotalSeconds - 60);
            cookie = day < 20 ? await RotateAsync(cookie) : cookie;
        }

        // Day 30 minus a few minutes: still alive, and the new cookie ends with the family, not 14 days later.
        var last = await RefreshAsync(cookie);
        Assert.Equal(HttpStatusCode.OK, last.Status);
        Assert.Equal(
            1L,
            await SqlAsync(
                """
                SELECT count(*) FROM refresh_tokens
                WHERE user_id = @u AND used_at IS NULL AND expires_at = family_created_at + interval '30 days'
                """,
                ("u", user.Id)));

        Advance(300);
        await AssertRejectedAsync(last.Cookie);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(user.Email)).Status);
    }

    [Fact]
    public async Task Logout_racing_a_refresh_never_leaves_a_usable_token()
    {
        for (var i = 0; i < 5; i++)
        {
            var user = await NewUserAsync();
            var refresh = RefreshAsync(user.Cookie);
            var logout = SendAsync(HttpMethod.Post, $"{Auth}/logout", new { }, cookie: user.Cookie, client: true);
            await Task.WhenAll(refresh, logout);

            Assert.Equal(HttpStatusCode.NoContent, (await logout).Status);
            if ((await refresh).Status == HttpStatusCode.OK)
            {
                await AssertRejectedAsync((await refresh).Cookie);
            }
        }
    }

    [Fact]
    public async Task Logout_all_ends_every_session_and_needs_a_signed_in_user()
    {
        var user = await NewUserAsync();
        var other = await SignInAsync(user.Email);
        AssertProblem(await PostAsync($"{Auth}/logout-all"), HttpStatusCode.Unauthorized, "unauthorized");

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync($"{Auth}/logout-all", user: user)).Status);

        await AssertRejectedAsync(user.Cookie);
        await AssertRejectedAsync(other.Cookie);
    }

    [Fact]
    public async Task Logout_without_a_session_is_harmless()
    {
        var response = await SendAsync(HttpMethod.Post, $"{Auth}/logout", new { }, client: true);
        Assert.Equal(HttpStatusCode.NoContent, response.Status);
    }

    [Theory]
    [InlineData("refresh")]
    [InlineData("logout")]
    public async Task Cookie_endpoints_need_the_client_header_and_a_json_content_type(string endpoint)
    {
        var user = await NewUserAsync();

        var noHeader = await SendAsync(HttpMethod.Post, $"{Auth}/{endpoint}", new { }, cookie: user.Cookie);
        AssertProblem(noHeader, HttpStatusCode.BadRequest, "client_header_required");

        foreach (var contentType in new[] { "text/plain", "application/x-www-form-urlencoded", null })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Auth}/{endpoint}");
            request.Headers.Add("Cookie", $"pingra_rt={user.Cookie}");
            request.Headers.Add("X-Pingra-Client", "web");
            request.Content = contentType is null ? null : new StringContent("{}", Encoding.UTF8, contentType);
            using var response = await Fixture.Http.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }

        await RotateAsync(user.Cookie); // untouched by the refused requests
    }

    [Fact]
    public async Task A_bearer_token_does_not_replace_the_cookie()
    {
        var user = await NewUserAsync();
        var response = await SendAsync(HttpMethod.Post, $"{Auth}/refresh", new { }, user.AccessToken, client: true);
        AssertProblem(response, HttpStatusCode.Unauthorized, "invalid_refresh_token");
    }
}
