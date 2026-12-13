using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class MigrationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PingraDbContext CreateContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder.UsePingraPostgres(connectionString);
        return new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation());
    }

    [Fact]
    public async Task Migrations_apply_to_an_empty_database_and_a_trivial_query_works()
    {
        var connectionString = await postgres.NewTestDatabaseAsync(Ct);
        await using var db = CreateContext(connectionString);

        await db.Database.MigrateAsync(Ct);

        var applied = await db.Database.GetAppliedMigrationsAsync(Ct);
        Assert.Contains(applied, m => m.EndsWith("_InitialSchema", StringComparison.Ordinal));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));

        var createdBy = await db.SchemaInfo.AsNoTracking().SingleAsync(x => x.Key == "schema.created_by", Ct);
        Assert.Equal("phase-0", createdBy.Value);
    }

    [Fact]
    public async Task Schema_uses_snake_case_names_and_timestamptz()
    {
        var connectionString = await postgres.NewTestDatabaseAsync(Ct);
        await using var db = CreateContext(connectionString);
        await db.Database.MigrateAsync(Ct);

        var columns = await db.Database
            .SqlQuery<ColumnInfo>($"""
                SELECT column_name AS "Name", data_type AS "Type"
                FROM information_schema.columns
                WHERE table_schema = 'public' AND table_name = 'schema_info'
                """)
            .ToDictionaryAsync(c => c.Name, c => c.Type, Ct);

        Assert.Equal(["id", "key", "updated_at", "value"], columns.Keys.Order());
        Assert.Equal("uuid", columns["id"]);
        Assert.Equal("timestamp with time zone", columns["updated_at"]);
    }

    [Fact]
    public async Task Inserted_rows_get_a_UUIDv7_key_and_round_trip_timestamps_in_UTC()
    {
        var connectionString = await postgres.NewTestDatabaseAsync(Ct);
        await using (var db = CreateContext(connectionString))
        {
            await db.Database.MigrateAsync(Ct);
        }

        var updatedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        Guid id;
        await using (var db = CreateContext(connectionString))
        {
            var row = new SchemaInfo { Key = "test.key", Value = "v", UpdatedAt = updatedAt };
            db.SchemaInfo.Add(row);
            await db.SaveChangesAsync(Ct);
            id = row.Id;
        }

        Assert.Equal(7, id.Version);

        await using (var db = CreateContext(connectionString))
        {
            var loaded = await db.SchemaInfo.AsNoTracking().SingleAsync(x => x.Id == id, Ct);
            Assert.Equal(updatedAt, loaded.UpdatedAt);
            Assert.Equal(TimeSpan.Zero, loaded.UpdatedAt.Offset);
        }
    }

    /// <summary>No release could create channels before, so there is nothing to encrypt. If there is, it must not stay readable unnoticed.</summary>
    [Fact]
    public async Task A_webhook_with_a_plain_text_target_stops_the_migration_that_encrypts_targets()
    {
        var connectionString = await postgres.NewTestDatabaseAsync(Ct);
        await using var db = CreateContext(connectionString);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261201124745_IncidentsAndAlerts", Ct);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO organizations (id, name, slug, plan_id, created_at) SELECT gen_random_uuid(), 'O', 'o-1', id, now() FROM plans LIMIT 1;
            INSERT INTO alert_channels (id, organization_id, type, name, target, is_enabled, scope, created_at, updated_at)
            SELECT gen_random_uuid(), id, 'Webhook', 'H', 'https://example.com/secret', true, 'AllMonitors', now(), now() FROM organizations
            """,
            Ct);
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => migrator.MigrateAsync("EncryptedWebhookTargets", Ct));
        Assert.Equal("ck_alert_channels_target", error.ConstraintName);

        await db.Database.ExecuteSqlRawAsync("UPDATE alert_channels SET type = 'Email', target = 'a@example.com'", Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
    }

    [Fact]
    public async Task Sessions_from_before_the_absolute_lifetime_get_the_start_of_their_family()
    {
        var connectionString = await postgres.NewTestDatabaseAsync(Ct);
        await using var db = CreateContext(connectionString);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("AccountsAndOrganizations", Ct);
        var user = Guid.NewGuid();
        var family = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO users (id, display_name, is_platform_admin, created_at, email, normalized_email, email_confirmed,
                               phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count)
            VALUES ({user}, 'x', false, now(), 'a@example.com', 'A@EXAMPLE.COM', true, false, false, true, 0);
            INSERT INTO refresh_tokens (id, user_id, family_id, token_hash, created_at, expires_at) VALUES
              ({Guid.NewGuid()}, {user}, {family}, 'h1', '2026-11-01Z', '2026-11-15Z'),
              ({Guid.NewGuid()}, {user}, {family}, 'h2', '2026-11-05Z', '2026-11-19Z'),
              ({Guid.NewGuid()}, {user}, {Guid.NewGuid()}, 'h3', '2026-11-07Z', '2026-11-21Z');
            """,
            Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var started = await db.RefreshTokens.OrderBy(t => t.TokenHash).Select(t => t.FamilyCreatedAt.Day).ToListAsync(Ct);
        Assert.Equal([1, 1, 7], started);
    }

    [Fact]
    public void The_model_has_no_changes_missing_from_the_migrations()
    {
        // Fails when an entity or configuration changed without "dotnet ef migrations add".
        using var db = CreateContext(postgres.ConnectionString);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private sealed record ColumnInfo(string Name, string Type);
}
