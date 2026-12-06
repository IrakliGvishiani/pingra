using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Pingra.Application.StatusPages;
using Pingra.Infrastructure.Persistence;
using Pingra.Infrastructure.Redis;
using Pingra.Integration.Tests.Fixtures;
using StackExchange.Redis;

namespace Pingra.Integration.Tests.StatusPages;

/// <summary>
/// The read model is cached in Redis under page version and organization version (ADR 0016). The Worker moves the organization
/// version when an incident opens or closes, so visitors see it within seconds; the lifetime is only a safety net.
/// </summary>
[Collection(AccountsCollection.Name)]
public sealed class PublicStatusCacheTests : StatusPagesTest
{
    public PublicStatusCacheTests(AccountsFixture fixture)
        : base(fixture) => fixture.Time.Freeze();

    private async Task<(Guid Org, string Monitor, string Slug, TestUser Owner)> SeedAsync()
    {
        var owner = await NewUserAsync();
        var org = await NewOrganizationAsync(owner);
        var monitor = Id(await CreateAsync(org, owner));
        await AddResultAsync(org, monitor, Now.AddMinutes(-1));
        var slug = NewPageSlug();
        await PublishAsync(org, await CreatePageAsync(org, owner, Body(slug, [(monitor, "Website")])), owner);
        return (org, monitor, slug, owner);
    }

    private async Task<string> StateAsync(string slug, HttpClient? client = null)
    {
        using var response = await (client ?? Fixture.Http).GetAsync($"{Public}/{slug}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("state").GetString()!;
    }

    private Task SignalAsync(Guid org) =>
        Fixture.Factory.Services.GetRequiredService<IStatusPageChanges>().OrganizationChangedAsync(org, Ct);

    [Fact]
    public async Task An_incident_shows_at_once_when_the_worker_signals_it_and_not_before()
    {
        var (org, monitor, slug, _) = await SeedAsync();
        Assert.Equal("operational", await StateAsync(slug));

        await AddIncidentAsync(org, monitor, Now, null);
        Assert.Equal("operational", await StateAsync(slug)); // still the cached answer

        await SignalAsync(org);
        Assert.Equal("down", await StateAsync(slug));

        await SqlAsync("UPDATE incidents SET status = 'Resolved', resolved_at = @t WHERE organization_id = @o", ("o", org), ("t", Now));
        await SignalAsync(org);
        Assert.Equal("operational", await StateAsync(slug));
    }

    [Fact]
    public async Task Without_a_signal_the_cached_answer_expires_after_its_lifetime()
    {
        var (org, monitor, slug, _) = await SeedAsync();
        var lifetime = Fixture.Factory.Services.GetRequiredService<IOptions<PublicStatusOptions>>().Value.CacheSeconds;
        Assert.Equal("operational", await StateAsync(slug));
        await AddIncidentAsync(org, monitor, Now, null);

        Advance(lifetime - 1);
        Assert.Equal("operational", await StateAsync(slug));
        Advance(1);
        Assert.Equal("down", await StateAsync(slug));
    }

    [Fact]
    public async Task A_signal_for_another_organization_changes_nothing()
    {
        var (org, monitor, slug, _) = await SeedAsync();
        Assert.Equal("operational", await StateAsync(slug));
        await AddIncidentAsync(org, monitor, Now, null);

        await SignalAsync(Guid.NewGuid());

        Assert.Equal("operational", await StateAsync(slug));
    }

    [Fact]
    public async Task Pausing_a_monitor_in_the_api_shows_at_once()
    {
        var (org, monitor, slug, owner) = await SeedAsync();
        Assert.Equal("operational", await StateAsync(slug));

        Assert.Equal(HttpStatusCode.OK, (await PostAsync($"{Root(org)}/{monitor}/pause", null, owner)).Status);

        Assert.Equal("unknown", await StateAsync(slug));
    }

    [Fact]
    public async Task The_cache_lives_in_redis_and_is_shared_by_all_api_instances()
    {
        var (org, monitor, slug, _) = await SeedAsync();
        await using var second = await Fixture.CreateSecondInstanceAsync();
        using var secondClient = second.CreateClient();

        Assert.Equal("operational", await StateAsync(slug));
        await AddIncidentAsync(org, monitor, Now, null);

        // The second instance has not read the page itself, yet it answers from the shared cache.
        Assert.Equal("operational", await StateAsync(slug, secondClient));
        await SignalAsync(org);
        Assert.Equal("down", await StateAsync(slug, secondClient));
    }
}

/// <summary>Redis is a cache here: without it the page is read from the database, and a signal is lost without an error.</summary>
public sealed class PublicStatusCacheWithoutRedisTests : IAsyncLifetime
{
    private ConnectionMultiplexer _redis = null!;

    private readonly Pingra.Integration.Tests.RateLimiting.TestMeterFactory _meters = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _redis = await ConnectionMultiplexer.ConnectAsync("127.0.0.1:1,abortConnect=false,connectTimeout=200,connectRetry=0");

    public async ValueTask DisposeAsync()
    {
        await _redis.DisposeAsync();
        _meters.Dispose();
    }

    [Fact]
    public async Task The_page_is_read_from_the_database_and_signals_do_not_fail()
    {
        var options = Options.Create(new RedisOptions { ConnectionString = "unused", KeyPrefix = "test:" });
        var versions = new RedisStatusPageVersions(_redis, options, new StatusPageSignalMetrics(_meters), NullLogger<RedisStatusPageVersions>.Instance);
        var cache = new RedisPublicStatusCache(
            _redis, versions, options, Options.Create(new PublicStatusOptions()), new FakeTimeProvider(), NullLogger<RedisPublicStatusCache>.Instance);
        var model = new PublicStatusPageDto("Title", null, false, "operational", DateTimeOffset.UnixEpoch, [], []);
        var reads = 0;

        var answer = await cache.GetOrAddAsync(new PublishedPage(Guid.NewGuid(), Guid.NewGuid(), 1), () => Task.FromResult(model with { Title = $"{++reads}" }));
        await versions.OrganizationChangedAsync(Guid.NewGuid(), Ct);

        Assert.Equal(("1", 1), (answer.Title, reads));
    }
}
