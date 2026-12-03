using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Concurrently, outside a transaction: check_results can be large, and a plain CREATE INDEX would block writes for the whole
    /// time. IF NOT EXISTS, so that a run that was interrupted can be repeated (an interrupted CONCURRENTLY leaves an invalid index:
    /// drop it and run again).
    /// </summary>
    public partial class ResultsByOrganization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_check_results_organization_id_checked_at ON check_results (organization_id, checked_at);",
                suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS ix_check_results_organization_id_checked_at;", suppressTransaction: true);
        }
    }
}
