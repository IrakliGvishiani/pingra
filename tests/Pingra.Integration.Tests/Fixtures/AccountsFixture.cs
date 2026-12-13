using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Pingra.Application.Email;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>Captures emails instead of sending them.</summary>
public sealed class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _messages = new();

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _messages.Enqueue(message);
        return Task.CompletedTask;
    }

    public IReadOnlyList<EmailMessage> To(string address) =>
        [.. _messages.Where(m => string.Equals(m.To, address, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Emails are sent after the response, so tests wait for the n-th message to an address.</summary>
    public async Task<EmailMessage> WaitAsync(string address, int count = 1)
    {
        for (var i = 0; i < 500; i++)
        {
            if (To(address) is { } messages && messages.Count >= count)
            {
                return messages[count - 1];
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"Email {count} to {address} did not arrive.");
    }
}

/// <summary>Drops every job, as if the emails were never prepared.</summary>
public sealed class SilentQueue : IEmailQueue
{
    public void Enqueue(EmailJob job)
    {
    }
}

/// <summary>Real time (or the given clock) plus an offset that tests move forward.</summary>
public sealed class ShiftedTimeProvider(TimeProvider? inner = null) : TimeProvider
{
    private readonly TimeProvider _inner = inner ?? System;

    private DateTimeOffset? _frozen;

    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => (_frozen ?? _inner.GetUtcNow()) + Offset;

    /// <summary>
    /// Stops the clock where it is, on a whole millisecond so that values survive a round trip through the database: from now on
    /// only <see cref="Offset"/> moves it, until <see cref="Thaw"/>.
    /// </summary>
    public void Freeze()
    {
        var now = _inner.GetUtcNow();
        _frozen ??= now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
    }

    public void Thaw() => _frozen = null;

    /// <summary>
    /// For tests that compare days computed in the test with days computed by the code: when midnight UTC is nearer than
    /// <paramref name="margin"/>, moves forward to just after it. Never backwards, so tokens and leases stay valid.
    /// </summary>
    public void StayClearOfMidnight(TimeSpan margin)
    {
        var now = GetUtcNow();
        var midnight = Pingra.Domain.Analytics.RollupSchedule.DayOf(now).AddDays(1);
        if (midnight - now < margin)
        {
            Offset += midnight - now + TimeSpan.FromSeconds(1);
        }
    }
}

/// <summary>One API host with fake email and controllable time, shared by the account tests.</summary>
public class AccountsFixture : IAsyncLifetime
{
    private readonly ApiFixture _containers = new();

    public FakeEmailSender Emails { get; } = new();

    public ShiftedTimeProvider Time { get; } = new();

    public PingraApiFactory Factory { get; private set; } = null!;

    public HttpClient Http { get; private set; } = null!;

    public virtual async ValueTask InitializeAsync()
    {
        await _containers.InitializeAsync();
        var database = await _containers.Postgres.NewTestDatabaseAsync(CancellationToken.None);
        Factory = await _containers.CreateFactoryAsync(
            configureServices: Configure, databaseConnectionString: database, settings: Settings, realRateLimits: RealRateLimits);
        Http = Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
    }

    /// <summary>Another API host on the same database and Redis, as behind a load balancer. The caller disposes it.</summary>
    public Task<PingraApiFactory> CreateSecondInstanceAsync() =>
        _containers.CreateFactoryAsync(configureServices: Configure, databaseConnectionString: Factory.DatabaseConnectionString, applyMigrations: false);

    public virtual async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await Factory.DisposeAsync();
        await _containers.DisposeAsync();
    }

    /// <summary>Settings of a derived fixture, on top of the defaults of the test host.</summary>
    protected virtual Dictionary<string, string?>? Settings => null;

    /// <summary>The real rate limit stores instead of the one that allows everything.</summary>
    protected virtual bool RealRateLimits => false;

    /// <summary>Services of a derived fixture, after the fakes of this one.</summary>
    protected virtual void ConfigureMore(IServiceCollection services)
    {
    }

    private void Configure(IServiceCollection services)
    {
        services.RemoveAll<IEmailSender>();
        services.AddSingleton<IEmailSender>(Emails);
        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(Time);
        ConfigureMore(services);
    }
}

[CollectionDefinition(Name)]
public sealed class AccountsCollection : ICollectionFixture<AccountsFixture>
{
    public const string Name = "Accounts";
}

public sealed record TestUser(Guid Id, string Email, string AccessToken, string Cookie);

/// <summary>A response that was read completely.</summary>
public sealed record ApiResponse(HttpStatusCode Status, string Body, HttpResponseHeaders Headers, string? ContentType)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;

    public string? Code => Json.GetProperty("code").GetString();

    public string? SetCookie => Headers.TryGetValues("Set-Cookie", out var values) ? values.Single() : null;

    /// <summary>The refresh token value from Set-Cookie.</summary>
    public string Cookie => SetCookie!.Split(';')[0].Split('=', 2)[1];

    public string Text(string property) => Json.GetProperty(property).GetString()!;
}

public abstract partial class AccountsTest(AccountsFixture fixture) : IDisposable
{
    /// <summary>Satisfies the policy and is an obvious placeholder.</summary>
    protected const string Password = "Change_Me-1234!";

    protected const string Auth = "/api/v1/auth";
    protected const string Orgs = "/api/v1/organizations";

    private int _counter;

    protected AccountsFixture Fixture => fixture;

    protected FakeEmailSender Emails => fixture.Emails;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        fixture.Time.Offset = TimeSpan.Zero;
        fixture.Time.Thaw();
        GC.SuppressFinalize(this);
    }

    protected void Advance(double seconds) => fixture.Time.Offset += TimeSpan.FromSeconds(seconds);

    protected string NewEmail() => $"u{Guid.NewGuid():N}{_counter++}@example.com";

    protected static string NewSlug() => $"org-{Guid.NewGuid():N}";

    protected async Task<ApiResponse> SendAsync(
        HttpMethod method, string path, object? body = null, string? token = null, string? cookie = null, bool client = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", $"pingra_rt={cookie}");
        }

        if (client)
        {
            request.Headers.Add("X-Pingra-Client", "web");
        }

        using var response = await fixture.Http.SendAsync(request, Ct);
        return new ApiResponse(
            response.StatusCode, await response.Content.ReadAsStringAsync(Ct), response.Headers, response.Content.Headers.ContentType?.MediaType);
    }

    protected Task<ApiResponse> PostAsync(string path, object? body = null, TestUser? user = null) =>
        SendAsync(HttpMethod.Post, path, body, user?.AccessToken);

    protected Task<ApiResponse> GetAsync(string path, TestUser? user = null) => SendAsync(HttpMethod.Get, path, null, user?.AccessToken);

    protected Task<ApiResponse> PatchAsync(string path, object body, TestUser user) =>
        SendAsync(HttpMethod.Patch, path, body, user.AccessToken);

    protected Task<ApiResponse> DeleteAsync(string path, TestUser user) => SendAsync(HttpMethod.Delete, path, null, user.AccessToken);

    protected Task<ApiResponse> RefreshAsync(string? cookie) =>
        SendAsync(HttpMethod.Post, $"{Auth}/refresh", new { }, cookie: cookie, client: true);

    protected Task<ApiResponse> LoginAsync(string email, string password = Password) =>
        PostAsync($"{Auth}/login", new { email, password });

    protected async Task<string> RegisterAsync(string? email = null)
    {
        email ??= NewEmail();
        var response = await PostAsync($"{Auth}/register", new { email, password = Password, displayName = "Test User" });
        Assert.Equal(HttpStatusCode.Accepted, response.Status);
        return email;
    }

    protected static string TokenFrom(EmailMessage message) => TokenPattern().Match(message.TextBody).Groups[1].Value;

    protected async Task<TestUser> NewUserAsync()
    {
        var email = await RegisterAsync();
        var confirmed = await PostAsync($"{Auth}/confirm-email", new { token = TokenFrom(await Emails.WaitAsync(email)) });
        Assert.Equal(HttpStatusCode.NoContent, confirmed.Status);
        return await SignInAsync(email);
    }

    protected async Task<TestUser> SignInAsync(string email)
    {
        var login = await LoginAsync(email);
        Assert.Equal(HttpStatusCode.OK, login.Status);
        var accessToken = login.Text("accessToken");
        var me = await SendAsync(HttpMethod.Get, $"{Auth}/me", token: accessToken);
        return new TestUser(me.Json.GetProperty("id").GetGuid(), email, accessToken, login.Cookie);
    }

    protected async Task<Guid> NewOrganizationAsync(TestUser owner)
    {
        var response = await PostAsync(Orgs, new { name = "Acme", slug = NewSlug() }, owner);
        Assert.Equal(HttpStatusCode.Created, response.Status);
        return response.Json.GetProperty("id").GetGuid();
    }

    /// <summary>Invites the user and returns the raw token from the email.</summary>
    protected async Task<string> InviteAsync(Guid org, TestUser inviter, string email, string role)
    {
        var already = Emails.To(email).Count;
        var response = await PostAsync($"{Orgs}/{org}/invitations", new { email, role }, inviter);
        Assert.Equal(HttpStatusCode.Created, response.Status);
        return TokenFrom(await Emails.WaitAsync(email, already + 1));
    }

    protected Task<ApiResponse> AcceptAsync(string token, TestUser user) =>
        PostAsync("/api/v1/invitations/accept", new { token }, user);

    protected async Task<TestUser> NewMemberAsync(Guid org, TestUser owner, string role)
    {
        var user = await NewUserAsync();
        var accepted = await AcceptAsync(await InviteAsync(org, owner, user.Email, role), user);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        return user;
    }

    /// <summary>Runs SQL directly, for state that the API cannot produce.</summary>
    protected async Task<object?> SqlAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.Factory.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync(Ct);
    }

    protected static void AssertProblem(ApiResponse response, HttpStatusCode status, string code)
    {
        Assert.True(response.Status == status, $"Expected {status} but got {response.Status}: {response.Body}");
        Assert.Equal("application/problem+json", response.ContentType);
        Assert.Equal(code, response.Code);
    }

    protected static void AssertField(ApiResponse response, string field, string code)
    {
        AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Contains(
            response.Json.GetProperty("errors").GetProperty(field).EnumerateArray(), e => e.GetProperty("code").GetString() == code);
    }

    [GeneratedRegex("#token=([A-Za-z0-9_-]+)")]
    private static partial Regex TokenPattern();
}
