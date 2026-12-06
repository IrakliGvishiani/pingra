using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Row level security below the EF query filters (ADR 0020). The application connects through a login in the role pingra_app,
    /// which owns nothing, so the policies apply to it; migrations run as the owner, which they do not restrict. The application
    /// tells the database who it acts for through session settings (see RowSecuritySession).
    /// </summary>
    public partial class RowLevelSecurity : Migration
    {
        /// <summary>Tables whose rows belong to one organization through organization_id.</summary>
        internal static readonly string[] TenantTables =
        [
            "alert_channels", "alert_deliveries", "api_keys", "audit_log", "check_results", "check_rollups", "incidents",
            "monitor_alert_channels", "monitors", "status_page_monitors", "status_pages",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'pingra_app') THEN
                        CREATE ROLE pingra_app NOLOGIN;
                    END IF;
                EXCEPTION WHEN duplicate_object THEN NULL; -- created at the same moment for another database of the cluster
                END $$;

                GRANT USAGE ON SCHEMA public TO pingra_app;
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO pingra_app;
                REVOKE INSERT, UPDATE, DELETE, TRUNCATE ON __ef_migrations_history FROM pingra_app;
                GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO pingra_app;
                -- Tables of later migrations (run by the same owner) are usable at once; their policies are not automatic,
                -- RowLevelSecurityTests finds a table of a tenant without one.
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO pingra_app;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO pingra_app;

                -- An empty or missing setting means "nobody"; one that is not an id fails instead of matching anything.
                CREATE FUNCTION pingra_tenant() RETURNS uuid LANGUAGE sql STABLE PARALLEL SAFE
                    AS $f$ SELECT nullif(current_setting('pingra.tenant_id', true), '')::uuid $f$;
                CREATE FUNCTION pingra_user() RETURNS uuid LANGUAGE sql STABLE PARALLEL SAFE
                    AS $f$ SELECT nullif(current_setting('pingra.user_id', true), '')::uuid $f$;
                CREATE FUNCTION pingra_user_email() RETURNS text LANGUAGE sql STABLE PARALLEL SAFE
                    AS $f$ SELECT nullif(current_setting('pingra.user_email', true), '') $f$;
                CREATE FUNCTION pingra_invitation() RETURNS text LANGUAGE sql STABLE PARALLEL SAFE
                    AS $f$ SELECT nullif(current_setting('pingra.invitation', true), '') $f$;
                CREATE FUNCTION pingra_system() RETURNS boolean LANGUAGE sql STABLE PARALLEL SAFE
                    AS $f$ SELECT coalesce(current_setting('pingra.system', true) = 'on', false) $f$;
                """);

            foreach (var table in TenantTables)
            {
                migrationBuilder.Sql(
                    $"""
                    ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                    CREATE POLICY tenant ON {table}
                        USING (organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system()))
                        WITH CHECK (organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system()));
                    """);
            }

            // The same rules as the EF query filters: inside a tenant that tenant; outside one, reading only what belongs to the
            // user personally, and the one invitation whose token was presented, with its organization. Writing needs a tenant.
            migrationBuilder.Sql(
                """
                ALTER TABLE organizations ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant ON organizations
                    USING (id = (SELECT pingra_tenant()) OR (SELECT pingra_system()))
                    WITH CHECK (id = (SELECT pingra_tenant()) OR (SELECT pingra_system()));
                CREATE POLICY personal ON organizations FOR SELECT
                    USING ((SELECT pingra_tenant()) IS NULL AND (
                        EXISTS (SELECT 1 FROM organization_members m WHERE m.organization_id = organizations.id AND m.user_id = (SELECT pingra_user()))
                        OR EXISTS (SELECT 1 FROM organization_invitations i
                                   WHERE i.organization_id = organizations.id AND i.token_hash = (SELECT pingra_invitation()))));

                ALTER TABLE organization_members ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant ON organization_members
                    USING (organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system()))
                    WITH CHECK (organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system()));
                CREATE POLICY personal ON organization_members FOR SELECT
                    USING ((SELECT pingra_tenant()) IS NULL AND user_id = (SELECT pingra_user()));

                ALTER TABLE organization_invitations ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant ON organization_invitations
                    USING (organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system()))
                    WITH CHECK (organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system()));
                CREATE POLICY personal ON organization_invitations FOR SELECT
                    USING ((SELECT pingra_tenant()) IS NULL AND (normalized_email = (SELECT pingra_user_email()) OR token_hash = (SELECT pingra_invitation())));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantTables)
            {
                migrationBuilder.Sql($"DROP POLICY tenant ON {table}; ALTER TABLE {table} DISABLE ROW LEVEL SECURITY;");
            }

            foreach (var table in new[] { "organizations", "organization_members", "organization_invitations" })
            {
                migrationBuilder.Sql($"DROP POLICY personal ON {table}; DROP POLICY tenant ON {table}; ALTER TABLE {table} DISABLE ROW LEVEL SECURITY;");
            }

            // The role stays: it belongs to the cluster and may serve other databases.
            migrationBuilder.Sql(
                """
                DROP FUNCTION pingra_tenant(); DROP FUNCTION pingra_user(); DROP FUNCTION pingra_user_email();
                DROP FUNCTION pingra_invitation(); DROP FUNCTION pingra_system();
                ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE SELECT, INSERT, UPDATE, DELETE ON TABLES FROM pingra_app;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE USAGE, SELECT ON SEQUENCES FROM pingra_app;
                REVOKE ALL ON ALL TABLES IN SCHEMA public FROM pingra_app;
                REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM pingra_app;
                REVOKE USAGE ON SCHEMA public FROM pingra_app;
                """);
        }
    }
}
