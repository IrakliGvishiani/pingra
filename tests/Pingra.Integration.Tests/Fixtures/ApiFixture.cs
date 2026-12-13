using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pingra.Api;
using Pingra.Infrastructure.RateLimiting;
using Testcontainers.Redis;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>Real PostgreSQL and Redis containers for API tests.</summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public const string RedisImage = "redis:8-alpine";

    private readonly RedisContainer _redis = new RedisBuilder(RedisImage).Build();

    public PostgresFixture Postgres { get; } = new();

    public string RedisConnectionString => _redis.GetConnectionString();

    public async ValueTask InitializeAsync() =>
        await Task.WhenAll(Postgres.InitializeAsync().AsTask(), _redis.StartAsync());

    public async ValueTask DisposeAsync()
    {
        await Postgres.DisposeAsync();
        await _redis.DisposeAsync();
    }

    public static string RandomKey() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    /// <summary>Creates an API host with its own fresh database.</summary>
    public async Task<PingraApiFactory> CreateFactoryAsync(
        string environment = "Development",
        string? redisConnectionString = null,
        Action<IServiceCollection>? configureServices = null,
        string? jwtSigningKey = null,
        string? databaseConnectionString = null,
        bool? applyMigrations = null,
        Dictionary<string, string?>? settings = null,
        bool realRateLimits = false)
    {
        var database = databaseConnectionString ?? await Postgres.NewTestDatabaseAsync(TestContext.Current.CancellationToken);
        return new PingraApiFactory(
            environment, database, redisConnectionString ?? RedisConnectionString, configureServices, jwtSigningKey ?? RandomKey(), applyMigrations, settings, realRateLimits);
    }
}

public sealed class PingraApiFactory(
    string environment,
    string databaseConnectionString,
    string redisConnectionString,
    Action<IServiceCollection>? configureServices,
    string jwtSigningKey,
    bool? applyMigrations,
    Dictionary<string, string?>? settings,
    bool realRateLimits = false) : WebApplicationFactory<ApiAssembly>
{
    public string DatabaseConnectionString => databaseConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            // As in production (ADR 0020): the API as a login of pingra_app under row level security, migrations as the owner.
            ["Database:ConnectionString"] = PostgresFixture.AppConnectionString(databaseConnectionString),
            ["Database:MigrationConnectionString"] = databaseConnectionString,
            ["Redis:ConnectionString"] = redisConnectionString,
            ["Jwt:SigningKey"] = jwtSigningKey,
            ["Secrets:Encryption:ActiveKeyId"] = "test",
            ["Secrets:Encryption:Keys:test"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Email:Host"] = "127.0.0.1",
            ["Email:FromAddress"] = "no-reply@pingra.localhost",
            // Hosts share one Redis: each keeps its own buckets.
            ["RateLimiting:KeyPrefix"] = $"test:{Guid.NewGuid():N}:rl:",
            ["RateLimiting:AuthPerMinute"] = "10000",
            ["RateLimiting:PublicStatusPerMinute"] = "10000",
            ["RateLimiting:ApiKeyPerMinute"] = "10000",
        }));

        if (settings is not null)
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        }

        if (applyMigrations is { } apply)
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Database:ApplyMigrationsOnStartup"] = apply.ToString() }));
        }

        // Tests that are not about limits move and freeze the shared clock, which would leave buckets empty in their time.
        // They get a store that allows everything; the middleware and its headers still run. Limits are tested with the real
        // stores (RateLimiting tests).
        if (!realRateLimits)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IRateLimitStore>();
                services.AddSingleton<IRateLimitStore, UnlimitedRateLimitStore>();
            });
        }

        if (configureServices is not null)
        {
            builder.ConfigureServices(configureServices);
        }
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "Api";
}

/// <summary>Allows every request and reports a full bucket. Only for tests that are not about rate limits.</summary>
public sealed class UnlimitedRateLimitStore : IRateLimitStore
{
    public Task<RateLimitDecision> TakeAsync(IReadOnlyList<RateLimitBucket> buckets, DateTimeOffset now, CancellationToken ct) =>
        Task.FromResult(new RateLimitDecision(true, buckets[0].Capacity, buckets[0].Capacity, TimeSpan.Zero, TimeSpan.Zero));
}
