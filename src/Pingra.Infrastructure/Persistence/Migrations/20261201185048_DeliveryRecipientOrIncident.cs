using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeliveryRecipientOrIncident : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_alert_deliveries_recipient",
                table: "alert_deliveries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_alert_deliveries_recipient",
                table: "alert_deliveries",
                sql: "(channel_id IS NULL OR recipient_user_id IS NULL) AND (channel_id IS NOT NULL OR recipient_user_id IS NOT NULL OR incident_id IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_alert_deliveries_recipient",
                table: "alert_deliveries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_alert_deliveries_recipient",
                table: "alert_deliveries",
                sql: "channel_id IS NULL OR recipient_user_id IS NULL");
        }
    }
}
