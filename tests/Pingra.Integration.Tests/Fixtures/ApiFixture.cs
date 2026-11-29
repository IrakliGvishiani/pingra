using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Api;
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
        Dictionary<string, string?>? settings = null)
    {
        var database = databaseConnectionString ?? await Postgres.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        return new PingraApiFactory(environment, database, redisConnectionString ?? RedisConnectionString, configureServices, jwtSigningKey ?? RandomKey(), applyMigrations, settings);
    }
}

public sealed class PingraApiFactory(
    string environment,
    string databaseConnectionString,
    string redisConnectionString,
    Action<IServiceCollection>? configureServices,
    string jwtSigningKey,
    bool? applyMigrations,
    Dictionary<string, string?>? settings) : WebApplicationFactory<ApiAssembly>
{
    public string DatabaseConnectionString => databaseConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = databaseConnectionString,
            ["Redis:ConnectionString"] = redisConnectionString,
            ["Jwt:SigningKey"] = jwtSigningKey,
            ["Secrets:Encryption:ActiveKeyId"] = "test",
            ["Secrets:Encryption:Keys:test"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Email:Host"] = "127.0.0.1",
            ["Email:FromAddress"] = "no-reply@pingra.localhost",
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
