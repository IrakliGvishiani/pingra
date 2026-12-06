using System.Security.Cryptography;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>
/// One real PostgreSQL container per test collection. Tests that need a clean schema create
/// their own database with <see cref="CreateDatabaseAsync"/>.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    /// <summary>Same major version as docker-compose.yml.</summary>
    public const string Image = "postgres:19-alpine";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image)
        .WithCommand("-c", "max_connections=150") // two pools per test database since ADR 0020: the owner's and the app's
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    /// <summary>Login of the application (ADR 0020): a member of pingra_app, not an owner of the tables, so row level security applies.</summary>
    public const string AppLogin = "pingra_test_app";

    /// <summary>Made up for each run: no password is written down anywhere.</summary>
    private static readonly string AppSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        // The group role is created by the migration as well; here first, so that the login can join it.
        await using var command = new NpgsqlCommand(
            $"CREATE ROLE pingra_app NOLOGIN; CREATE ROLE {AppLogin} LOGIN IN ROLE pingra_app PASSWORD '{AppSecret}'",
            connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The same database, as the application connects to it: through the app login instead of the owner.</summary>
    public static string AppConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(database) { Username = AppLogin, Password = AppSecret }.ConnectionString;

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Creates an empty database and returns a connection string for it.</summary>
    public async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var name = $"test_{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // Idle connections close after seconds, not minutes: hundreds of test databases share one server.
        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name, ConnectionIdleLifetime = 2, ConnectionPruningInterval = 1 }.ConnectionString;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Postgres";
}
