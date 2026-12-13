using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pingra.Application.Common;
using Pingra.Application.Administration;
using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure;
using Pingra.Infrastructure.Persistence;
using Pingra.Infrastructure.Persistence.RowSecurity;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Persistence;

/// <summary>
/// The settings of row level security follow the scope (ADR 0020): they are set whenever a connection is opened and whenever the
/// tenant, the user or the system access change on an open one. A pooled connection never carries them into the next scope.
/// The EF query filters are switched off in these tests, so that only the database protects.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class RowSecuritySessionTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly Guid _a = Guid.CreateVersion7();
    private readonly Guid _b = Guid.CreateVersion7();
    private ServiceProvider _services = null!;
    private string _owner = string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _owner = await postgres.NewTestDatabaseAsync(Ct);
        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder.UsePingraPostgres(_owner);
        await using (var db = new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation()))
        {
            await db.Database.MigrateAsync(Ct);
        }

        foreach (var org in new[] { _a, _b })
        {
            await using var connection = new NpgsqlConnection(_owner);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO organizations (id, name, slug, plan_id, created_at) VALUES (@o, 'Org', 'org-' || replace(@o::text, '-', ''), @plan, now());
                INSERT INTO monitors (id, organization_id, name, url, method, headers, expected_status, interval_seconds, timeout_seconds,
                                      failure_threshold, recovery_threshold, is_paused, state, consecutive_failures, consecutive_successes,
                                      next_run_at, settings_version, created_at, updated_at)
                VALUES (gen_random_uuid(), @o, 'M', 'https://example.com/', 'GET', '[]', '200-299', 300, 10, 3, 2, false, 'Up', 0, 0,
                        now(), 1, now(), now());
                """,
                connection);
            command.Parameters.AddWithValue("o", org);
            command.Parameters.AddWithValue("plan", Plan.ProId);
            await command.ExecuteNonQueryAsync(Ct);
        }

        // One pooled connection, never reset by Npgsql: whatever a scope leaves on it, the next one finds.
        var app = new NpgsqlConnectionStringBuilder(PostgresFixture.AppConnectionString(_owner)) { MaxPoolSize = 1, NoResetOnClose = true };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Database:ConnectionString"] = app.ConnectionString })
            .Build();
        _services = new ServiceCollection().AddLogging().AddPingraPersistence(configuration).BuildServiceProvider();
    }

    public async ValueTask DisposeAsync() => await _services.DisposeAsync();

    private static Task<int> CountMonitorsAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<PingraDbContext>().Monitors.IgnoreQueryFilters().CountAsync(Ct);

    private static Task<int> BackendAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<PingraDbContext>().Database
            .SqlQueryRaw<int>("""SELECT pg_backend_pid() AS "Value" """).SingleAsync(Ct);

    /// <summary>
    /// The list of the platform admin is the one read of the API across tenants. It sees every organization while it reads, and the
    /// scope sees nothing of other tenants afterwards: the way past row level security is closed again at once.
    /// </summary>
    [Fact]
    public async Task The_platform_directory_sees_every_organization_and_closes_the_way_past_row_level_security_again()
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddPingraPersistence(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Database:ConnectionString"] = PostgresFixture.AppConnectionString(_owner) })
                .Build())
            .AddPingraPlatformAdministration()
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(_a, OrganizationRole.Owner);
        Assert.Equal(1, await CountMonitorsAsync(scope));

        var page = await scope.ServiceProvider.GetRequiredService<IPlatformOrganizations>().ListAsync(new PageRequest(1, 100), Ct);

        Assert.Equal(new[] { _a, _b }.Order(), page.Items.Select(o => o.Id).Order()); // both ids come from the same millisecond
        Assert.All(page.Items, o => Assert.Equal(1, o.MonitorCount));
        Assert.False(scope.ServiceProvider.GetRequiredService<SystemAccess>().IsOpen);
        Assert.Equal(1, await CountMonitorsAsync(scope));
    }

    [Fact]
    public async Task A_pooled_connection_does_not_carry_a_tenant_into_the_next_scope()
    {
        int backend;
        await using (var first = _services.CreateAsyncScope())
        {
            first.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(_a, OrganizationRole.Owner);
            Assert.Equal(1, await CountMonitorsAsync(first));
            backend = await BackendAsync(first);
        }

        await using var second = _services.CreateAsyncScope();
        Assert.Equal(backend, await BackendAsync(second)); // really the same connection
        Assert.Equal(0, await CountMonitorsAsync(second));
    }

    [Fact]
    public async Task A_pooled_connection_does_not_carry_the_system_access_into_the_next_scope()
    {
        await using (var first = _services.CreateAsyncScope())
        {
            using (first.ServiceProvider.GetRequiredService<SystemAccess>().Open())
            {
                Assert.Equal(2, await CountMonitorsAsync(first));
            }
        }

        await using var second = _services.CreateAsyncScope();
        Assert.Equal(0, await CountMonitorsAsync(second));
    }

    [Fact]
    public async Task A_scope_that_opens_again_does_not_trust_what_another_scope_left_on_the_pooled_connection()
    {
        await using var first = _services.CreateAsyncScope();
        first.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(_a, OrganizationRole.Owner);
        Assert.Equal(1, await CountMonitorsAsync(first)); // tenant A sent; the connection goes back to the pool

        await using (var second = _services.CreateAsyncScope())
        {
            using (second.ServiceProvider.GetRequiredService<SystemAccess>().Open())
            {
                Assert.Equal(2, await CountMonitorsAsync(second)); // the same physical connection, now with system access
            }
        }

        Assert.Equal(1, await CountMonitorsAsync(first)); // the first scope gets it back and must send tenant A again
    }

    [Fact]
    public async Task On_a_connection_that_stays_open_the_settings_follow_the_tenant_and_the_system_access()
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        await db.Database.OpenConnectionAsync(Ct);

        Assert.Equal(0, await CountMonitorsAsync(scope));
        using (scope.ServiceProvider.GetRequiredService<SystemAccess>().Open())
        {
            Assert.Equal(2, await CountMonitorsAsync(scope));
        }

        Assert.Equal(0, await CountMonitorsAsync(scope));
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(_b, OrganizationRole.Owner);
        Assert.Equal(1, await CountMonitorsAsync(scope));
        Assert.Equal(_b, await db.Monitors.IgnoreQueryFilters().Select(m => m.OrganizationId).SingleAsync(Ct));
    }

    [Fact]
    public async Task A_rollback_that_brings_back_older_settings_does_not_leave_the_system_access_open()
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        await db.Database.OpenConnectionAsync(Ct);
        using (scope.ServiceProvider.GetRequiredService<SystemAccess>().Open())
        {
            Assert.Equal(2, await CountMonitorsAsync(scope)); // "on", outside a transaction
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            Assert.Equal(0, await CountMonitorsAsync(scope)); // "off", inside the transaction
            await transaction.RollbackAsync(Ct); // PostgreSQL takes "off" back: "on" again
        }

        Assert.Equal(0, await CountMonitorsAsync(scope));
    }

    [Fact]
    public async Task Settings_are_sent_once_per_change_not_before_every_command()
    {
        await using var scope = _services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Enter(_a, OrganizationRole.Owner);
        var db = scope.ServiceProvider.GetRequiredService<PingraDbContext>();
        await db.Database.OpenConnectionAsync(Ct);
        var session = scope.ServiceProvider.GetRequiredService<RowSecuritySession>();

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(1, await CountMonitorsAsync(scope));
        }

        Assert.Equal(1, session.Applied);
    }
}
