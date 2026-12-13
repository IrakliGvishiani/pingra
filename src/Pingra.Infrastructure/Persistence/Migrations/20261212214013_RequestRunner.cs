using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <summary>The request runner (ADR 0023): its limits on the plans, and the history of each organization.</summary>
    public partial class RequestRunner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "request_history_size",
                table: "plans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "request_runs_per_day",
                table: "plans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "request_runs_per_minute",
                table: "plans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "request_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    method = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    url = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    body_type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    body = table.Column<string>(type: "text", nullable: true),
                    body_omitted = table.Column<bool>(type: "boolean", nullable: false),
                    status_code = table.Column<int>(type: "integer", nullable: true),
                    error_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    duration_ms = table.Column<int>(type: "integer", nullable: false),
                    ran_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    headers = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_request_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_request_runs_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "plans",
                keyColumn: "id",
                keyValue: new Guid("019ad0a8-0000-7000-8000-000000000101"),
                columns: new[] { "request_history_size", "request_runs_per_day", "request_runs_per_minute" },
                values: new object[] { 20, 100, 10 });

            migrationBuilder.UpdateData(
                table: "plans",
                keyColumn: "id",
                keyValue: new Guid("019ad0a8-0000-7000-8000-000000000102"),
                columns: new[] { "request_history_size", "request_runs_per_day", "request_runs_per_minute" },
                values: new object[] { 200, 2000, 60 });

            migrationBuilder.CreateIndex(
                name: "ix_request_runs_organization_id_ran_at",
                table: "request_runs",
                columns: new[] { "organization_id", "ran_at" });

            // A tenant table: the same policy as the others (ADR 0020). The grants come from the default privileges.
            migrationBuilder.Sql(
                """
                ALTER TABLE request_runs ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant ON request_runs
                    USING (organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system()))
                    WITH CHECK (organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system()));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP POLICY tenant ON request_runs; ALTER TABLE request_runs DISABLE ROW LEVEL SECURITY;");

            migrationBuilder.DropTable(
                name: "request_runs");

            migrationBuilder.DropColumn(
                name: "request_history_size",
                table: "plans");

            migrationBuilder.DropColumn(
                name: "request_runs_per_day",
                table: "plans");

            migrationBuilder.DropColumn(
                name: "request_runs_per_minute",
                table: "plans");
        }
    }
}
