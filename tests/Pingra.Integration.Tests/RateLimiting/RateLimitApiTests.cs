using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Pingra.Application.Email;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.RateLimiting;

/// <summary>Lets a test choose the client address of each request.</summary>
public sealed class TestClientAddress : IStartupFilter
{
    public const string Header = "X-Test-Client";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out var address))
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
            }

            return nextMiddleware(context);
        });
        next(app);
    };
}

/// <summary>
/// Each test gets its own API host with small limits and a frozen clock that only the test moves. The rate limits themselves
/// live in the shared Redis container, under a prefix of their own per host.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RateLimitApiTests(ApiFixture fixture) : IAsyncDisposable
{
    private const string A = "198.51.100.1";
    private const string B = "198.51.100.2";
    private const string Setup = "203.0.113.9";

    private readonly ShiftedTimeProvider _time = new();
    private readonly FakeEmailSender _emails = new();
    private int _setupAddresses;
    private PingraApiFactory? _factory;
    private HttpClient? _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => _client!;

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    private async Task StartAsync(Dictionary<string, string?> settings, string? redis = null)
    {
        _time.Freeze();
        _factory = await fixture.CreateFactoryAsync(
            applyMigrations: true,
            realRateLimits: true,
            redisConnectionString: redis,
            settings: settings,
            configureServices: services =>
            {
                services.AddSingleton<IStartupFilter, TestClientAddress>();
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(_time);
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(_emails);
            });
        _client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, string address, object? body = null, string? bearer = null, string? apiKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(TestClientAddress.Header, address);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (apiKey is not null)
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        return await Client.SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> LoginAsync(string address) =>
        SendAsync(HttpMethod.Post, "/api/v1/auth/login", address, new { email = "nobody@example.com", password = "Change_Me-1234!" });

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    /// <summary>Signs up from addresses of its own, so the setup never uses a bucket that the test looks at.</summary>
    private async Task<(string Token, Guid Org)> NewOwnerAsync()
    {
        string Address() => $"203.0.113.{++_setupAddresses}";

        var email = $"u{Guid.NewGuid():N}@example.com";
        const string Password = "Change_Me-1234!";
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(HttpMethod.Post, "/api/v1/auth/register", Address(), new { email, password = Password, displayName = "U" })).StatusCode);
        var token = System.Text.RegularExpressions.Regex.Match((await _emails.WaitAsync(email)).TextBody, "#token=([A-Za-z0-9_-]+)").Groups[1].Value;
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, "/api/v1/auth/confirm-email", Address(), new { token })).StatusCode);
        var login = await SendAsync(HttpMethod.Post, "/api/v1/auth/login", Address(), new { email, password = Password });
        var accessToken = (await login.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("accessToken").GetString()!;
        var org = await SendAsync(HttpMethod.Post, "/api/v1/organizations", Address(), new { name = "Acme", slug = $"o-{Guid.NewGuid():N}" }, accessToken);
        return (accessToken, (await org.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
    }

    private async Task<string> NewKeyAsync(string token, Guid org, string address)
    {
        var created = await SendAsync(
            HttpMethod.Post, $"/api/v1/organizations/{org}/api-keys", address, new { name = "CI", scopes = new[] { "monitors:read" } }, token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("key").GetString()!;
    }

    private async Task SqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_factory!.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task AssertLimitedAsync(HttpResponseMessage response, int limit, int retryAfterSeconds)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("rate_limited", (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        Assert.Equal(TimeSpan.FromSeconds(retryAfterSeconds), response.Headers.RetryAfter?.Delta);
        Assert.Equal(limit.ToString(System.Globalization.CultureInfo.InvariantCulture), Header(response, "X-RateLimit-Limit"));
        Assert.Equal("0", Header(response, "X-RateLimit-Remaining"));
        Assert.NotNull(Header(response, "X-RateLimit-Reset"));
    }

    [Fact]
    public async Task Auth_endpoints_are_limited_per_client_address_with_headers_and_refill_with_time()
    {
        await StartAsync(new() { ["RateLimiting:AuthPerMinute"] = "3" });
        using var log = new MeasurementLog(_factory!.Services.GetRequiredService<IMeterFactory>());

        var remaining = new List<string?>();
        for (var i = 0; i < 3; i++)
        {
            var response = await LoginAsync(A);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("3", Header(response, "X-RateLimit-Limit"));
            remaining.Add(Header(response, "X-RateLimit-Remaining"));
        }

        Assert.Equal(["2", "1", "0"], remaining);
        await AssertLimitedAsync(await LoginAsync(A), limit: 3, retryAfterSeconds: 20);
        await AssertLimitedAsync(
            await SendAsync(HttpMethod.Post, "/api/v1/auth/register", A, new { email = "x@example.com", password = "x", displayName = "x" }),
            limit: 3,
            retryAfterSeconds: 20);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(B)).StatusCode);
        Assert.Equal(2, log.Sum("pingra.rate_limit.rejections", "policy=auth"));

        _time.Offset = TimeSpan.FromSeconds(19);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(A)).StatusCode);
        _time.Offset = TimeSpan.FromSeconds(20);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(A)).StatusCode);
    }

    [Fact]
    public async Task Retry_after_is_rounded_up_so_that_waiting_that_long_is_enough()
    {
        // 7 per minute: a token comes back every 8.57 seconds.
        await StartAsync(new() { ["RateLimiting:AuthPerMinute"] = "7" });
        for (var i = 0; i < 7; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(A)).StatusCode);
        }

        await AssertLimitedAsync(await LoginAsync(A), limit: 7, retryAfterSeconds: 9);
        _time.Offset = TimeSpan.FromSeconds(8);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(A)).StatusCode);
        _time.Offset = TimeSpan.FromSeconds(9);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(A)).StatusCode);
    }

    public static TheoryData<string> AuthEndpoints => new()
    {
        "/api/v1/auth/register", "/api/v1/auth/confirm-email", "/api/v1/auth/resend-confirmation", "/api/v1/auth/login",
        "/api/v1/auth/refresh", "/api/v1/auth/forgot-password", "/api/v1/auth/reset-password", "/api/v1/invitations/preview",
        "/api/v1/invitations/accept",
    };

    [Theory]
    [MemberData(nameof(AuthEndpoints))]
    public async Task Every_unauthenticated_and_auth_endpoint_is_limited_per_address(string path)
    {
        await StartAsync(new() { ["RateLimiting:AuthPerMinute"] = "7" });

        var response = await SendAsync(HttpMethod.Post, path, A, new { });

        Assert.Equal("7", Header(response, "X-RateLimit-Limit"));
        Assert.Equal("6", Header(response, "X-RateLimit-Remaining"));
    }

    [Fact]
    public async Task Public_status_pages_are_limited_per_address_and_other_endpoints_are_not()
    {
        await StartAsync(new() { ["RateLimiting:PublicStatusPerMinute"] = "2" });

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/v1/public/status/no-such-page", A)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/v1/public/status/no-such-page", A)).StatusCode);
        var limited = await SendAsync(HttpMethod.Get, "/api/v1/public/status/no-such-page", A);
        await AssertLimitedAsync(limited, limit: 2, retryAfterSeconds: 30);
        Assert.False(limited.Headers.Contains("Set-Cookie"));

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/api/v1/public/status/no-such-page", B)).StatusCode);
        var health = await SendAsync(HttpMethod.Get, "/health/live", A);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Null(Header(health, "X-RateLimit-Limit"));
    }

    [Fact]
    public async Task Signed_in_requests_are_limited_per_user_wherever_they_come_from_and_other_users_are_not_touched()
    {
        await StartAsync(new() { ["RateLimiting:UserPerMinute"] = "4" });
        var (alice, org) = await NewOwnerAsync(); // creating the organization took one
        var (bob, _) = await NewOwnerAsync();
        var monitors = $"/api/v1/organizations/{org}/monitors";

        foreach (var address in new[] { A, B, A })
        {
            var allowed = await SendAsync(HttpMethod.Get, monitors, address, bearer: alice);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            Assert.Equal("4", Header(allowed, "X-RateLimit-Limit"));
        }

        await AssertLimitedAsync(await SendAsync(HttpMethod.Get, monitors, B, bearer: alice), limit: 4, retryAfterSeconds: 15);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/v1/auth/me", A, bearer: bob)).StatusCode);

        // Sign-in endpoints keep their own limit per address; they do not use the bucket of the user.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(A)).StatusCode);

        _time.Offset += TimeSpan.FromSeconds(15); // 4 per minute: one comes back every 15 seconds
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, monitors, A, bearer: alice)).StatusCode);
    }

    [Fact]
    public async Task Each_key_has_its_own_limit_wherever_it_comes_from()
    {
        await StartAsync(new() { ["RateLimiting:ApiKeyPerMinute"] = "2" });
        var (token, org) = await NewOwnerAsync();
        await SqlAsync("UPDATE plans SET max_api_keys = 5 WHERE name = 'Free'");
        var key = await NewKeyAsync(token, org, A);
        var sibling = await NewKeyAsync(token, org, A);
        var (otherToken, otherOrg) = await NewOwnerAsync();
        var otherKey = await NewKeyAsync(otherToken, otherOrg, A);
        var monitors = $"/api/v1/organizations/{org}/monitors";

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: key)).StatusCode);
        var second = await SendAsync(HttpMethod.Get, monitors, B, apiKey: key);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(("2", "0"), (Header(second, "X-RateLimit-Limit"), Header(second, "X-RateLimit-Remaining")));

        await AssertLimitedAsync(await SendAsync(HttpMethod.Get, monitors, A, apiKey: key), limit: 2, retryAfterSeconds: 30);

        // Another key of the same organization, and a key of another organization, have buckets of their own.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: sibling)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/v1/organizations/{otherOrg}/monitors", A, apiKey: otherKey)).StatusCode);
    }

    [Fact]
    public async Task All_keys_of_an_organization_share_the_limit_of_its_plan()
    {
        await StartAsync(new() { ["RateLimiting:ApiKeyPerMinute"] = "100" });
        var (token, org) = await NewOwnerAsync();
        await SqlAsync("UPDATE plans SET max_api_keys = 5, api_requests_per_minute = 3 WHERE name = 'Free'");
        var first = await NewKeyAsync(token, org, A);
        var second = await NewKeyAsync(token, org, A);
        var monitors = $"/api/v1/organizations/{org}/monitors";

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: second)).StatusCode);
        var third = await SendAsync(HttpMethod.Get, monitors, A, apiKey: first);
        Assert.Equal(("3", "0"), (Header(third, "X-RateLimit-Limit"), Header(third, "X-RateLimit-Remaining")));

        await AssertLimitedAsync(await SendAsync(HttpMethod.Get, monitors, A, apiKey: second), limit: 3, retryAfterSeconds: 20);
    }

    /// <summary>
    /// A plan change by a platform admin applies to the next request of a key, without a restart and without a cache to expire: the
    /// limit of the organization is read with every verified key, and a bucket of the new size starts full (docs/plans.md).
    /// </summary>
    [Fact]
    public async Task A_plan_change_applies_to_the_next_request_in_both_directions()
    {
        await StartAsync(new() { ["RateLimiting:ApiKeyPerMinute"] = "1000" });
        var (token, org) = await NewOwnerAsync();
        await SqlAsync("UPDATE plans SET api_requests_per_minute = 3 WHERE name = 'Free'");
        await SqlAsync($"UPDATE users SET is_platform_admin = true WHERE id IN (SELECT user_id FROM organization_members WHERE organization_id = '{org}')");
        async Task ChangePlanAsync(string plan) => Assert.Equal(
            HttpStatusCode.OK, (await SendAsync(HttpMethod.Patch, $"/api/v1/admin/organizations/{org}/plan", B, new { plan }, token)).StatusCode);
        await ChangePlanAsync("Pro");
        var key = await NewKeyAsync(token, org, A);
        var monitors = $"/api/v1/organizations/{org}/monitors";
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal("600", Header(await SendAsync(HttpMethod.Get, monitors, A, apiKey: key), "X-RateLimit-Limit"));
        }

        await ChangePlanAsync("Free");
        var downgraded = await SendAsync(HttpMethod.Get, monitors, A, apiKey: key);
        Assert.Equal(HttpStatusCode.OK, downgraded.StatusCode);
        Assert.Equal(("3", "2"), (Header(downgraded, "X-RateLimit-Limit"), Header(downgraded, "X-RateLimit-Remaining")));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: key)).StatusCode);
        await AssertLimitedAsync(await SendAsync(HttpMethod.Get, monitors, A, apiKey: key), limit: 3, retryAfterSeconds: 20);

        await ChangePlanAsync("Pro");
        var upgraded = await SendAsync(HttpMethod.Get, monitors, A, apiKey: key);
        Assert.Equal(HttpStatusCode.OK, upgraded.StatusCode);
        Assert.Equal("600", Header(upgraded, "X-RateLimit-Limit"));
    }

    [Fact]
    public async Task Keys_and_addresses_are_counted_apart()
    {
        await StartAsync(new() { ["RateLimiting:ApiKeyPerMinute"] = "1", ["RateLimiting:AuthPerMinute"] = "1" });
        var (token, org) = await NewOwnerAsync();
        var key = await NewKeyAsync(token, org, Setup);
        var monitors = $"/api/v1/organizations/{org}/monitors";

        // The address uses up its auth bucket; the key at the same address is not affected.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(A)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(A)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: key)).StatusCode);

        // The key uses up its bucket; another address with the same key is refused. The owner of the key, signed in, has a bucket
        // of their own (the limit per user, 600 by default).
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(HttpMethod.Get, monitors, B, apiKey: key)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(B)).StatusCode);
        var signedIn = await SendAsync(HttpMethod.Get, monitors, A, bearer: token);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal("600", Header(signedIn, "X-RateLimit-Limit"));
    }

    [Fact]
    public async Task Failed_key_attempts_count_against_the_address()
    {
        await StartAsync(new() { ["RateLimiting:AuthPerMinute"] = "2" });
        var monitors = $"/api/v1/organizations/{Guid.NewGuid()}/monitors";
        var garbage = "pgr_" + new string('0', 16) + "_" + new string('1', 64);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: garbage)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, monitors, A, apiKey: garbage)).StatusCode);
        await AssertLimitedAsync(await SendAsync(HttpMethod.Get, monitors, A, apiKey: garbage), limit: 2, retryAfterSeconds: 30);
        await AssertLimitedAsync(await LoginAsync(A), limit: 2, retryAfterSeconds: 30);
    }

    [Fact]
    public async Task Without_redis_the_api_stays_up_and_limits_in_process()
    {
        await StartAsync(new() { ["RateLimiting:AuthPerMinute"] = "2" }, redis: "127.0.0.1:1,connectTimeout=300,connectRetry=0");
        using var log = new MeasurementLog(_factory!.Services.GetRequiredService<IMeterFactory>());

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(A)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(A)).StatusCode);
        await AssertLimitedAsync(await LoginAsync(A), limit: 2, retryAfterSeconds: 30);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(B)).StatusCode);

        Assert.Equal(4, log.Sum("pingra.rate_limit.store_fallbacks"));
    }
}
