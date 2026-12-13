using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Persistence;

/// <summary>
/// Row level security below the EF query filters (ADR 0020), checked with raw SQL as the application role: what a query that
/// forgot its filter, or a hand-written statement, can see and change. The settings are the ones the application sets on each
/// connection.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class RowLevelSecurityTests(PostgresFixture postgres) : IAsyncLifetime
{
    /// <summary>Every table with rows of a tenant. A new one must be added here and get a policy.</summary>
    public static readonly string[] TenantTables =
    [
        "alert_channels", "alert_deliveries", "api_keys", "audit_log", "check_results", "check_rollups", "incidents",
        "monitor_alert_channels", "monitors", "organization_invitations", "organization_members", "organizations",
        "request_runs", "status_page_monitors", "status_pages",
    ];

    private const string InvitationHash = "a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90";

    private readonly Guid _a = Guid.CreateVersion7();
    private readonly Guid _b = Guid.CreateVersion7();
    private readonly Guid _userA = Guid.CreateVersion7();
    private readonly Guid _userB = Guid.CreateVersion7();
    private string _owner = string.Empty;
    private string _app = string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _owner = await postgres.NewTestDatabaseAsync(Ct);
        _app = PostgresFixture.AppConnectionString(_owner);
        var builder = new DbContextOptionsBuilder<PingraDbContext>();
        builder.UsePingraPostgres(_owner);
        await using (var db = new PingraDbContext(builder.Options, new CurrentTenant(), new AnonymousUser(), new PresentedInvitation()))
        {
            await db.Database.MigrateAsync(Ct);
        }

        foreach (var (org, user) in new[] { (_a, _userA), (_b, _userB) })
        {
            await OwnerAsync(
                """
                INSERT INTO organizations (id, name, slug, plan_id, created_at) VALUES (@o, 'Org', 'org-' || replace(@o::text, '-', ''), @plan, now());
                INSERT INTO users (id, display_name, is_platform_admin, created_at, user_name, normalized_user_name, email, normalized_email,
                                   email_confirmed, phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count)
                VALUES (@u, 'U', false, now(), @u::text, upper(@u::text), @u::text || '@example.com', upper(@u::text || '@example.com'),
                        true, false, false, true, 0);
                INSERT INTO organization_members (organization_id, user_id, role, joined_at) VALUES (@o, @u, 'Owner', now());
                INSERT INTO monitors (id, organization_id, name, url, method, headers, expected_status, interval_seconds, timeout_seconds,
                                      failure_threshold, recovery_threshold, is_paused, state, consecutive_failures, consecutive_successes,
                                      next_run_at, settings_version, created_at, updated_at)
                VALUES (gen_random_uuid(), @o, 'M', 'https://example.com/', 'GET', '[]', '200-299', 300, 10, 3, 2, false, 'Up', 0, 0,
                        now(), 1, now(), now());
                """,
                ("o", org), ("u", user), ("plan", Plan.ProId));
        }

        await OwnerAsync(
            """
            INSERT INTO organization_invitations (id, organization_id, email, normalized_email, role, token_hash, invited_by, created_at, expires_at)
            VALUES (gen_random_uuid(), @o, 'guest@example.com', 'GUEST@EXAMPLE.COM', 'Viewer', @h, @u, now(), now() + interval '7 days')
            """,
            ("o", _b), ("u", _userB), ("h", InvitationHash));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<object?> OwnerAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(_owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>Runs one statement as the application, with the session settings that the application would set.</summary>
    private async Task<object?> AppAsync(
        string sql, Guid? tenant = null, Guid? user = null, string? email = null, string? invitation = null, bool system = false,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(_app);
        await connection.OpenAsync(Ct);
        await using (var settings = new NpgsqlCommand(
            """
            SELECT set_config('pingra.tenant_id', @t, false), set_config('pingra.user_id', @u, false),
                   set_config('pingra.user_email', @e, false), set_config('pingra.invitation', @i, false),
                   set_config('pingra.system', @s, false)
            """,
            connection))
        {
            settings.Parameters.AddWithValue("t", tenant?.ToString() ?? string.Empty);
            settings.Parameters.AddWithValue("u", user?.ToString() ?? string.Empty);
            settings.Parameters.AddWithValue("e", email ?? string.Empty);
            settings.Parameters.AddWithValue("i", invitation ?? string.Empty);
            settings.Parameters.AddWithValue("s", system ? "on" : string.Empty);
            await settings.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>Runs one statement as the application without setting anything, like a connection fresh from the pool.</summary>
    private async Task<object?> BareAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_app);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    [Fact]
    public async Task The_application_role_owns_nothing_and_cannot_pass_by_the_policies()
    {
        Assert.Equal(false, await BareAsync("SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = current_user"));
        Assert.Equal(0L, await BareAsync("SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tableowner = current_user"));
        Assert.Equal(true, await BareAsync("SELECT pg_has_role(current_user, 'pingra_app', 'MEMBER')"));
    }

    [Fact]
    public async Task Every_table_of_a_tenant_has_row_level_security_and_a_policy()
    {
        var protectedTables = (string)(await OwnerAsync(
            """
            SELECT string_agg(c.relname, ',' ORDER BY c.relname)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relrowsecurity
              AND EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid)
            """))!;
        var tablesWithATenant = (string)(await OwnerAsync(
            """
            SELECT string_agg(DISTINCT table_name, ',' ORDER BY table_name) FROM information_schema.columns
            WHERE table_schema = 'public' AND (column_name = 'organization_id' OR table_name = 'organizations')
            """))!;

        Assert.Equal(string.Join(',', TenantTables), tablesWithATenant);
        Assert.Equal(string.Join(',', TenantTables), protectedTables);
    }

    [Fact]
    public async Task Policies_read_the_settings_once_per_statement_not_once_per_row()
    {
        // A bare call is evaluated for every row: 8.8 ms instead of 1.9 ms for 7,200 rows (RowLevelSecurityCostTests, ADR 0020).
        var perRow = await OwnerAsync(
            """
            SELECT string_agg(tablename || '.' || policyname, ',') FROM pg_policies
            WHERE schemaname = 'public'
              AND regexp_replace(coalesce(qual, '') || coalesce(with_check, ''), '\(\s*SELECT pingra_\w+\(\) AS pingra_\w+\)', '', 'g') ~ 'pingra_'
            """);
        Assert.Null(perRow is DBNull ? null : perRow);
        Assert.True((long)(await OwnerAsync("SELECT count(*) FROM pg_policies WHERE schemaname = 'public'"))! >= 17);
    }

    [Fact]
    public async Task The_application_role_may_read_and_write_every_table_but_only_read_the_migration_history()
    {
        var missing = await OwnerAsync(
            """
            SELECT string_agg(c.relname, ',') FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relname <> '__ef_migrations_history'
              AND NOT has_table_privilege('pingra_app', c.oid, 'SELECT, INSERT, UPDATE, DELETE')
            """);
        Assert.Null(missing is DBNull ? null : missing);
        Assert.Equal(true, await OwnerAsync("SELECT has_table_privilege('pingra_app', 'public.__ef_migrations_history', 'SELECT')"));
        Assert.Equal(false, await OwnerAsync("SELECT has_table_privilege('pingra_app', 'public.__ef_migrations_history', 'INSERT, UPDATE, DELETE, TRUNCATE')"));
    }

    [Fact]
    public async Task Without_any_setting_no_row_of_any_tenant_is_visible()
    {
        Assert.Equal(2L, await OwnerAsync("SELECT count(*) FROM monitors"));
        foreach (var table in TenantTables)
        {
            Assert.Equal(0L, await BareAsync($"SELECT count(*) FROM {table}"));
        }
    }

    [Fact]
    public async Task A_tenant_sees_only_its_own_rows()
    {
        Assert.Equal(1L, await AppAsync("SELECT count(*) FROM monitors", tenant: _a));
        Assert.Equal(_a, await AppAsync("SELECT organization_id FROM monitors", tenant: _a));
        Assert.Equal(_a, await AppAsync("SELECT id FROM organizations", tenant: _a));
        Assert.Equal(1L, await AppAsync("SELECT count(*) FROM organization_members", tenant: _a));
        Assert.Equal(0L, await AppAsync("SELECT count(*) FROM organization_invitations", tenant: _a));
    }

    [Fact]
    public async Task A_tenant_cannot_change_delete_or_add_rows_of_another()
    {
        Assert.Equal(0, await ExecuteAsync("UPDATE monitors SET name = 'Hacked' WHERE organization_id = @b", _a));
        Assert.Equal(0, await ExecuteAsync("DELETE FROM monitors WHERE organization_id = @b", _a));
        Assert.Equal(0, await ExecuteAsync("UPDATE organizations SET name = 'Hacked' WHERE id = @b", _a));

        // Moving an own row to another tenant, and adding one there, are refused outright.
        var moved = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("UPDATE monitors SET organization_id = @b", _a));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, moved.SqlState);
        var added = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            "INSERT INTO organization_members (organization_id, user_id, role, joined_at) VALUES (@b, @u, 'Owner', now())", _a));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, added.SqlState);

        Assert.Equal("M", await OwnerAsync("SELECT name FROM monitors WHERE organization_id = @b", ("b", _b)));
        Assert.Equal(1L, await OwnerAsync("SELECT count(*) FROM monitors WHERE organization_id = @a", ("a", _a)));
    }

    [Fact]
    public async Task The_history_of_the_request_runner_belongs_to_its_organization_only()
    {
        const string insert =
            """
            INSERT INTO request_runs (id, organization_id, user_id, method, url, body_type, body_omitted, duration_ms, ran_at, headers)
            VALUES (gen_random_uuid(), @b, @u, 'GET', 'https://example.com/', 'None', false, 1, now(), '[]')
            """;
        await OwnerAsync(insert.Replace("@b", "@o", StringComparison.Ordinal), ("o", _a), ("u", _userA));
        await OwnerAsync(insert.Replace("@b", "@o", StringComparison.Ordinal), ("o", _b), ("u", _userB));

        Assert.Equal(1L, await AppAsync("SELECT count(*) FROM request_runs", tenant: _a));
        Assert.Equal(_a, await AppAsync("SELECT organization_id FROM request_runs", tenant: _a));
        Assert.Equal(0, await ExecuteAsync("DELETE FROM request_runs WHERE organization_id = @b", _a));
        Assert.Equal(0, await ExecuteAsync("UPDATE request_runs SET url = 'https://evil.example/' WHERE organization_id = @b", _a));
        var added = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(insert, _a));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, added.SqlState);
        Assert.Equal(2L, await AppAsync("SELECT count(*) FROM request_runs", system: true));
    }

    private async Task<int> ExecuteAsync(string sql, Guid tenant)
    {
        await using var connection = new NpgsqlConnection(_app);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT set_config('pingra.tenant_id', @t, false); {sql}", connection);
        command.Parameters.AddWithValue("t", tenant.ToString());
        command.Parameters.AddWithValue("b", _b);
        command.Parameters.AddWithValue("u", _userA);
        return await command.ExecuteNonQueryAsync(Ct); // Npgsql counts the rows of the UPDATE or DELETE only
    }

    [Fact]
    public async Task The_system_path_of_the_worker_sees_every_tenant()
    {
        Assert.Equal(2L, await AppAsync("SELECT count(*) FROM monitors", system: true));
        Assert.Equal(2L, await AppAsync("SELECT count(*) FROM organizations", system: true));
    }

    [Fact]
    public async Task Outside_a_tenant_a_user_sees_only_their_own_organizations_and_memberships_and_cannot_write()
    {
        Assert.Equal(_a, await AppAsync("SELECT id FROM organizations", user: _userA));
        Assert.Equal(_userA, await AppAsync("SELECT user_id FROM organization_members", user: _userA));
        Assert.Equal(1L, await AppAsync("SELECT count(*) FROM organization_members", user: _userA));
        Assert.Equal(0L, await AppAsync("SELECT count(*) FROM monitors", user: _userA));
        Assert.Equal(0, Convert.ToInt32(await AppAsync("WITH u AS (UPDATE organizations SET name = 'Hacked' RETURNING 1) SELECT count(*) FROM u", user: _userA)));
    }

    [Fact]
    public async Task An_invitation_is_visible_only_by_its_email_or_its_presented_token_and_then_with_its_organization()
    {
        Assert.Equal(1L, await AppAsync("SELECT count(*) FROM organization_invitations", email: "GUEST@EXAMPLE.COM"));
        Assert.Equal(0L, await AppAsync("SELECT count(*) FROM organization_invitations", email: "OTHER@EXAMPLE.COM"));
        Assert.Equal(1L, await AppAsync("SELECT count(*) FROM organization_invitations", invitation: InvitationHash));
        Assert.Equal(_b, await AppAsync("SELECT id FROM organizations", invitation: InvitationHash));
        Assert.Equal(0L, await AppAsync("SELECT count(*) FROM organization_invitations", invitation: new string('0', 64)));
    }

    [Fact]
    public async Task A_setting_that_is_not_an_id_fails_instead_of_widening_the_view()
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => BareAsync(
            "SELECT set_config('pingra.tenant_id', 'not-a-uuid', false); SELECT count(*) FROM monitors"));
        Assert.Equal(PostgresErrorCodes.InvalidTextRepresentation, error.SqlState);
    }

    [Fact]
    public async Task The_application_role_cannot_switch_the_protection_off()
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => BareAsync("ALTER TABLE monitors DISABLE ROW LEVEL SECURITY"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        var drop = await Assert.ThrowsAsync<PostgresException>(() => BareAsync("DROP POLICY tenant ON monitors"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, drop.SqlState);
    }
}
