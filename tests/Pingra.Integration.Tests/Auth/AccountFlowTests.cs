using System.Net;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Auth;

[Collection(AccountsCollection.Name)]
public sealed class AccountFlowTests(AccountsFixture fixture) : AccountsTest(fixture)
{
    [Fact]
    public async Task Register_confirm_login_refresh_logout()
    {
        var email = await RegisterAsync();

        var early = await LoginAsync(email);
        AssertProblem(early, HttpStatusCode.Forbidden, "email_not_confirmed");
        Assert.Null(early.SetCookie);

        var mail = await Emails.WaitAsync(email);
        Assert.Contains("http://localhost:4200/auth/confirm-email#token=", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("http://localhost:4200/auth/confirm-email#token=", mail.HtmlBody, StringComparison.Ordinal);
        var token = TokenFrom(mail);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync($"{Auth}/confirm-email", new { token })).Status);
        AssertProblem(await PostAsync($"{Auth}/confirm-email", new { token }), HttpStatusCode.BadRequest, "invalid_token");

        var user = await SignInAsync(email);
        var refreshed = await RefreshAsync(user.Cookie);
        Assert.Equal(HttpStatusCode.OK, refreshed.Status);
        Assert.NotEqual(user.Cookie, refreshed.Cookie);
        var me = await SendAsync(HttpMethod.Get, $"{Auth}/me", token: refreshed.Text("accessToken"));
        Assert.Equal(email, me.Text("email"));
        Assert.False(me.Json.GetProperty("isPlatformAdmin").GetBoolean());

        var logout = await SendAsync(HttpMethod.Post, $"{Auth}/logout", new { }, cookie: refreshed.Cookie, client: true);
        Assert.Equal(HttpStatusCode.NoContent, logout.Status);
        Assert.Contains("expires=Thu, 01 Jan 1970", logout.SetCookie, StringComparison.OrdinalIgnoreCase);
        AssertProblem(await RefreshAsync(refreshed.Cookie), HttpStatusCode.Unauthorized, "invalid_refresh_token");
    }

    [Fact]
    public async Task Access_token_has_only_the_agreed_claims_and_lives_15_minutes()
    {
        var user = await NewUserAsync();
        await NewOrganizationAsync(user);
        var login = await LoginAsync(user.Email);

        var jwt = new JsonWebToken(login.Text("accessToken"));

        Assert.Equal(
            ["aud", "email", "exp", "iat", "iss", "nbf", "platform_admin", "sub"],
            jwt.Claims.Select(c => c.Type).Order(StringComparer.Ordinal));
        Assert.Equal(TimeSpan.FromMinutes(15), jwt.ValidTo - jwt.ValidFrom);
        Assert.Equal("HS256", jwt.Alg);
        Assert.Equal(900, login.Json.GetProperty("expiresIn").GetInt32());
        Assert.Equal("Bearer", login.Text("tokenType"));
        Assert.Equal(["accessToken", "expiresIn", "tokenType"], login.Json.EnumerateObject().Select(p => p.Name).Order());
        Assert.True(login.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task Me_requires_a_valid_unmodified_token()
    {
        var user = await NewUserAsync();
        AssertProblem(await GetAsync($"{Auth}/me"), HttpStatusCode.Unauthorized, "unauthorized");

        var parts = user.AccessToken.Split('.');
        var payload = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1].Replace('-', '+').Replace('_', '/').PadRight((parts[1].Length + 3) / 4 * 4, '=')));
        static string Encode(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var promoted = Encode(payload.Replace("\"platform_admin\":false", "\"platform_admin\":true", StringComparison.Ordinal));

        foreach (var forged in new[] { $"{parts[0]}.{promoted}.{parts[2]}", $"{Encode("{\"alg\":\"none\"}")}.{promoted}." })
        {
            var response = await SendAsync(HttpMethod.Get, $"{Auth}/me", token: forged);
            AssertProblem(response, HttpStatusCode.Unauthorized, "unauthorized");
        }
    }

    [Fact]
    public async Task Register_answers_the_same_for_a_taken_address_and_does_not_change_the_account()
    {
        var user = await NewUserAsync();
        var body = new { email = user.Email.ToUpperInvariant(), password = "Other-Change_Me-99", displayName = "Intruder" };

        var taken = await PostAsync($"{Auth}/register", body);
        var fresh = await PostAsync($"{Auth}/register", new { email = NewEmail(), body.password, body.displayName });

        Assert.Equal((fresh.Status, fresh.Body), (taken.Status, taken.Body));
        var notice = await Emails.WaitAsync(user.Email, 2);
        Assert.Contains("already have", notice.Subject, StringComparison.Ordinal);
        Assert.DoesNotContain("token=", notice.TextBody, StringComparison.Ordinal);
        AssertProblem(await LoginAsync(user.Email, body.password), HttpStatusCode.Unauthorized, "invalid_credentials");
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(user.Email)).Status);
        Assert.Equal("Test User", (await GetAsync($"{Auth}/me", user)).Text("displayName"));
    }

    [Fact]
    public async Task Concurrent_registrations_of_one_address_create_one_account()
    {
        var email = NewEmail();
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            PostAsync($"{Auth}/register", new { email, password = Password, displayName = "Racer" })));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Accepted, r.Status));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM users WHERE email = @e", ("e", email)));
    }

    [Theory]
    [InlineData("resend-confirmation")]
    [InlineData("forgot-password")]
    public async Task Email_requests_answer_the_same_for_known_and_unknown_addresses(string endpoint)
    {
        var known = await RegisterAsync();
        await Emails.WaitAsync(known);
        var unknown = NewEmail();

        var unknownResponse = await PostAsync($"{Auth}/{endpoint}", new { email = unknown });
        var knownResponse = await PostAsync($"{Auth}/{endpoint}", new { email = known });

        Assert.Equal(HttpStatusCode.Accepted, knownResponse.Status);
        Assert.Equal((knownResponse.Status, knownResponse.Body), (unknownResponse.Status, unknownResponse.Body));

        // The queue is FIFO: once the second email is out, the first job is done as well.
        await Emails.WaitAsync(known, 2);
        Assert.Empty(Emails.To(unknown));
    }

    [Fact]
    public async Task Resending_to_a_confirmed_address_sends_nothing()
    {
        var user = await NewUserAsync();
        await PostAsync($"{Auth}/resend-confirmation", new { email = user.Email });
        var marker = await RegisterAsync();
        await Emails.WaitAsync(marker);
        Assert.Single(Emails.To(user.Email));
    }

    [Fact]
    public async Task Resending_invalidates_the_previous_link_and_links_expire()
    {
        var email = await RegisterAsync();
        var first = TokenFrom(await Emails.WaitAsync(email));
        await PostAsync($"{Auth}/resend-confirmation", new { email });
        var second = TokenFrom(await Emails.WaitAsync(email, 2));

        AssertProblem(await PostAsync($"{Auth}/confirm-email", new { token = first }), HttpStatusCode.BadRequest, "invalid_token");
        Advance(24 * 3600 + 1);
        AssertProblem(await PostAsync($"{Auth}/confirm-email", new { token = second }), HttpStatusCode.BadRequest, "invalid_token");
    }

    [Fact]
    public async Task Unknown_user_wrong_password_and_lockout_are_indistinguishable()
    {
        var user = await NewUserAsync();
        var unknown = await LoginAsync(NewEmail());
        ApiResponse wrong = null!;
        for (var i = 0; i < 5; i++)
        {
            wrong = await LoginAsync(user.Email, "wrong");
        }

        // Locked now: even the right password is refused, with the same answer.
        var locked = await LoginAsync(user.Email);

        foreach (var response in new[] { unknown, wrong, locked })
        {
            AssertProblem(response, HttpStatusCode.Unauthorized, "invalid_credentials");
            Assert.Equal(unknown.Text("detail"), response.Text("detail"));
        }

        await SqlAsync("UPDATE users SET lockout_end = now() - interval '1 second' WHERE id = @id", ("id", user.Id));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(user.Email)).Status);
    }

    [Fact]
    public async Task Parallel_guesses_cannot_bypass_the_lockout_counter()
    {
        var user = await NewUserAsync();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => LoginAsync(user.Email, "wrong")));

        Assert.True((bool)(await SqlAsync("SELECT lockout_end > now() FROM users WHERE id = @id", ("id", user.Id)))!);
        AssertProblem(await LoginAsync(user.Email), HttpStatusCode.Unauthorized, "invalid_credentials");
    }

    [Fact]
    public async Task A_successful_login_resets_the_failure_counter()
    {
        var user = await NewUserAsync();
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 4; i++)
            {
                await LoginAsync(user.Email, "wrong");
            }

            Assert.Equal(HttpStatusCode.OK, (await LoginAsync(user.Email)).Status);
        }
    }

    [Fact]
    public async Task Password_reset_sets_the_password_ends_all_sessions_and_the_lockout()
    {
        const string NewPassword = "Brand-New_Change_Me-7";
        var user = await NewUserAsync();
        var second = await SignInAsync(user.Email);
        for (var i = 0; i < 5; i++)
        {
            await LoginAsync(user.Email, "wrong");
        }

        await PostAsync($"{Auth}/forgot-password", new { email = user.Email });
        var mail = await Emails.WaitAsync(user.Email, 2);
        Assert.Contains("/auth/reset-password#token=", mail.TextBody, StringComparison.Ordinal);
        var token = TokenFrom(mail);

        // A weak password does not use up the link.
        AssertField(await PostAsync($"{Auth}/reset-password", new { token, newPassword = "weak" }), "newPassword", "password_too_short");
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync($"{Auth}/reset-password", new { token, newPassword = NewPassword })).Status);

        AssertProblem(await RefreshAsync(user.Cookie), HttpStatusCode.Unauthorized, "invalid_refresh_token");
        AssertProblem(await RefreshAsync(second.Cookie), HttpStatusCode.Unauthorized, "invalid_refresh_token");
        AssertProblem(await LoginAsync(user.Email), HttpStatusCode.Unauthorized, "invalid_credentials");
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(user.Email, NewPassword)).Status);
        AssertProblem(
            await PostAsync($"{Auth}/reset-password", new { token, newPassword = NewPassword }), HttpStatusCode.BadRequest, "invalid_token");
    }

    [Fact]
    public async Task Reset_links_expire_after_an_hour_and_are_not_confirmation_links()
    {
        var user = await NewUserAsync();
        await PostAsync($"{Auth}/forgot-password", new { email = user.Email });
        var token = TokenFrom(await Emails.WaitAsync(user.Email, 2));

        AssertProblem(await PostAsync($"{Auth}/confirm-email", new { token }), HttpStatusCode.BadRequest, "invalid_token");
        Advance(3601);
        AssertProblem(
            await PostAsync($"{Auth}/reset-password", new { token, newPassword = Password }), HttpStatusCode.BadRequest, "invalid_token");
    }

    [Fact]
    public async Task Parallel_use_of_one_reset_link_succeeds_once()
    {
        var user = await NewUserAsync();
        await PostAsync($"{Auth}/forgot-password", new { email = user.Email });
        var token = TokenFrom(await Emails.WaitAsync(user.Email, 2));

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            PostAsync($"{Auth}/reset-password", new { token, newPassword = Password })));

        Assert.Single(responses, r => r.Status == HttpStatusCode.NoContent);
        Assert.Equal(4, responses.Count(r => r.Status == HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Tokens_are_stored_as_hashes_only()
    {
        var user = await NewUserAsync();
        await PostAsync($"{Auth}/forgot-password", new { email = user.Email });
        var reset = TokenFrom(await Emails.WaitAsync(user.Email, 2));

        foreach (var (table, value) in new[] { ("refresh_tokens", user.Cookie), ("one_time_tokens", reset) })
        {
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value)));
            Assert.Equal(1L, await SqlAsync($"SELECT count(*) FROM {table} WHERE token_hash = @v", ("v", hash)));
            Assert.Equal(0L, await SqlAsync($"SELECT count(*) FROM {table} t WHERE t::text LIKE '%' || @v || '%'", ("v", value)));
        }
    }

    [Theory]
    [InlineData("Short1!", "password_too_short")]
    [InlineData("change_me-1234!", "password_requires_upper")]
    [InlineData("CHANGE_ME-1234!", "password_requires_lower")]
    [InlineData("Change_Me-abcd!", "password_requires_digit")]
    [InlineData("ChangeMe12345", "password_requires_symbol")]
    [InlineData(null, "required")]
    public async Task Password_policy_is_enforced(string? password, string code)
    {
        var response = await PostAsync($"{Auth}/register", new { email = NewEmail(), password, displayName = "X" });
        AssertField(response, "password", code);
    }

    [Fact]
    public async Task All_invalid_fields_are_reported_with_codes()
    {
        var response = await PostAsync($"{Auth}/register", new { email = "nope", password = new string('a', 129), displayName = " " });
        AssertField(response, "email", "invalid_format");
        AssertField(response, "password", "too_long");
        AssertField(response, "displayName", "required");
    }

    [Theory]
    [InlineData("{ not json", "application/json", HttpStatusCode.BadRequest, "malformed_request")]
    [InlineData("", "application/json", HttpStatusCode.BadRequest, "malformed_request")]
    [InlineData("{\"email\":42}", "application/json", HttpStatusCode.BadRequest, "malformed_request")]
    [InlineData("email=a", "application/x-www-form-urlencoded", HttpStatusCode.UnsupportedMediaType, "unsupported_media_type")]
    public async Task Unreadable_requests_are_problems_without_internals(
        string body, string contentType, HttpStatusCode status, string code)
    {
        using var content = new StringContent(body, Encoding.UTF8, contentType);
        using var response = await Fixture.Http.PostAsync($"{Auth}/login", content, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(status, response.StatusCode);
        Assert.Contains($"\"code\":\"{code}\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("LoginRequest", text, StringComparison.Ordinal);
    }
}
