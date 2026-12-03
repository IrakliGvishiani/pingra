using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RollupsAndJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "check_rollups",
                columns: table => new
                {
                    monitor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    granularity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    bucket_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    total = table.Column<int>(type: "integer", nullable: false),
                    counted = table.Column<int>(type: "integer", nullable: false),
                    successes = table.Column<int>(type: "integer", nullable: false),
                    failures = table.Column<int>(type: "integer", nullable: false),
                    latency_count = table.Column<int>(type: "integer", nullable: false),
                    latency_sum_ms = table.Column<long>(type: "bigint", nullable: false),
                    latency_min_ms = table.Column<int>(type: "integer", nullable: true),
                    latency_max_ms = table.Column<int>(type: "integer", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    errors = table.Column<string>(type: "jsonb", nullable: false),
                    histogram = table.Column<int[]>(type: "integer[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_rollups", x => new { x.monitor_id, x.granularity, x.bucket_start });
                    table.ForeignKey(
                        name: "fk_check_rollups_monitors_monitor_id",
                        column: x => x.monitor_id,
                        principalTable: "monitors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "worker_jobs",
                columns: table => new
                {
                    name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    lease_owner = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    watermark = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_worker_jobs", x => x.name);
                });

            migrationBuilder.InsertData(
                table: "worker_jobs",
                columns: new[] { "name", "lease_owner", "lease_until", "watermark" },
                values: new object[,]
                {
                    { "retention", null, null, null },
                    { "rollups", null, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "ix_check_rollups_organization_id_granularity_bucket_start",
                table: "check_rollups",
                columns: new[] { "organization_id", "granularity", "bucket_start" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "check_rollups");

            migrationBuilder.DropTable(
                name: "worker_jobs");
        }
    }
}
