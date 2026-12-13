using System.Collections.Concurrent;
using System.Security.Cryptography;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>
/// One real PostgreSQL container per test collection. Tests that need a clean schema create their own database with
/// <see cref="NewTestDatabaseAsync"/>, the one way to create one (TestDatabaseGuardTests); the fixture owns every database it creates
/// and drops it after its test (<see cref="TestDatabases"/>).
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

    /// <summary>The container goes, and with it every database that is left: the ones of the fixture and of its last test.</summary>
    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Databases whose test has finished (<see cref="TestDatabases.Release"/>), to be dropped before the next one is made.</summary>
    private readonly ConcurrentQueue<string> _released = new();

    /// <summary>
    /// Creates an empty database and returns a connection string for it. Created during a test (its constructor, InitializeAsync
    /// or body), it belongs to that test and is dropped once the test has finished, passed or failed; created by a fixture, it lives
    /// as long as the fixture. The databases of finished tests are dropped first, here, and not in the hook at the end of the test:
    /// the test class is disposed after that hook, and its pools and workers must not lose their database while it does.
    /// </summary>
    public async Task<string> NewTestDatabaseAsync(CancellationToken cancellationToken = default)
    {
        await DropReleasedAsync();
        var name = $"test_{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (TestContext.Current.Test is { } test)
        {
            TestDatabases.Register(test.UniqueID, this, name);
        }

        return ConnectionStringOf(name);
    }

    internal void Released(string name) => _released.Enqueue(name);

    // Idle connections close after seconds, not minutes: many test databases share one server.
    private string ConnectionStringOf(string name) =>
        new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name, ConnectionIdleLifetime = 2, ConnectionPruningInterval = 1 }.ConnectionString;

    /// <summary>
    /// Without dropping, one container collected more than 200 migrated databases in a full run, about 9 MB each in the page cache
    /// of Docker's VM; the memory of the machine ran out and opening a connection took longer than its timeout. FORCE ends sessions
    /// that are still open, for example of a pool that was not disposed.
    /// </summary>
    private async Task DropReleasedAsync()
    {
        while (_released.TryDequeue(out var name))
        {
            var database = ConnectionStringOf(name);
            NpgsqlConnection.ClearPool(new NpgsqlConnection(database));
            NpgsqlConnection.ClearPool(new NpgsqlConnection(AppConnectionString(database)));
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Postgres";
}
