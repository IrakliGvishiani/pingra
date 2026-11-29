using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Api.Auth;
using Pingra.Application.Common;
using Pingra.Application.Email;
using Pingra.Domain.Common;
using Pingra.Infrastructure;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Contracts;

/// <summary>What the code expects from a clock: UTC, moving forward, working timers.</summary>
public abstract class TimeProviderContract
{
    protected abstract TimeProvider Clock { get; }

    [Fact]
    public void Now_is_in_UTC() => Assert.Equal(TimeSpan.Zero, Clock.GetUtcNow().Offset);

    [Fact]
    public async Task Time_moves_forward()
    {
        var before = Clock.GetUtcNow();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.True(Clock.GetUtcNow() > before);
    }

    [Fact]
    public async Task Timers_fire()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10), Clock);
        Assert.True(await timer.WaitForNextTickAsync(TestContext.Current.CancellationToken));
    }
}

public sealed class SystemTimeProviderContract : TimeProviderContract
{
    protected override TimeProvider Clock => TimeProvider.System;
}

public sealed class ShiftedTimeProviderContract : TimeProviderContract
{
    protected override TimeProvider Clock { get; } = new ShiftedTimeProvider { Offset = TimeSpan.FromDays(20) };
}

/// <summary>Without an authenticated caller both values are null, and asking never throws.</summary>
public abstract class NoCallerContract
{
    protected abstract ICurrentUser User { get; }

    [Fact]
    public void Nobody_has_no_id_and_no_email()
    {
        Assert.Null(User.Id);
        Assert.Null(User.NormalizedEmail);
    }
}

public sealed class AnonymousUserContract : NoCallerContract
{
    protected override ICurrentUser User { get; } = new AnonymousUser();
}

public sealed class HttpCurrentUserOutsideARequestContract : NoCallerContract
{
    protected override ICurrentUser User { get; } = Http.User(null);
}

public sealed class HttpCurrentUserWithoutATokenContract : NoCallerContract
{
    protected override ICurrentUser User { get; } = Http.User(new DefaultHttpContext());
}

public sealed class HttpCurrentUserTests
{
    [Fact]
    public void Reads_the_claims_of_the_access_token()
    {
        var id = Guid.NewGuid();
        var user = Http.User(Http.Context(("sub", id.ToString()), ("email", "Bob@Example.com")));
        Assert.Equal((id, "BOB@EXAMPLE.COM"), (user.Id!.Value, user.NormalizedEmail));
    }

    [Fact]
    public void A_malformed_subject_is_nobody() => Assert.Null(Http.User(Http.Context(("sub", "not-a-guid"))).Id);
}

file static class Http
{
    public static DefaultHttpContext Context(params (string Type, string Value)[] claims) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test")),
    };

    public static ICurrentUser User(HttpContext? context)
    {
        var services = new ServiceCollection().AddLogging().AddPingraAuthentication().BuildServiceProvider();
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
        return services.CreateScope().ServiceProvider.GetRequiredService<ICurrentUser>();
    }
}

/// <summary>Enqueuing happens inside requests whose timing must not reveal anything: it never blocks and never throws.</summary>
public abstract class EmailQueueContract
{
    private static readonly EmailJob _job = new EmailJob.PasswordReset(EmailAddress.Require("a@example.com", "email"));

    protected abstract IEmailQueue Queue { get; }

    [Fact]
    public void Accepts_jobs_without_blocking_even_when_nobody_reads_them()
    {
        var started = TimeProvider.System.GetTimestamp();
        for (var i = 0; i < 5000; i++)
        {
            Queue.Enqueue(_job);
        }

        Assert.True(TimeProvider.System.GetElapsedTime(started) < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Can_be_used_in_parallel() => Parallel.For(0, 500, _ => Queue.Enqueue(_job));
}

public sealed class ChannelEmailQueueContract : EmailQueueContract
{
    protected override IEmailQueue Queue { get; } = new ServiceCollection()
        .AddLogging()
        .AddPingraEmail(new ConfigurationBuilder().Build())
        .BuildServiceProvider()
        .GetRequiredService<IEmailQueue>();
}

public sealed class SilentQueueContract : EmailQueueContract
{
    protected override IEmailQueue Queue { get; } = new SilentQueue();
}
