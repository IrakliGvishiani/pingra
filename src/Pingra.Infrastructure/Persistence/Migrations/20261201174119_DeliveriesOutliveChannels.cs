using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeliveriesOutliveChannels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_alert_deliveries_alert_channels_channel_id",
                table: "alert_deliveries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_alert_deliveries_recipient",
                table: "alert_deliveries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_alert_deliveries_recipient",
                table: "alert_deliveries",
                sql: "channel_id IS NULL OR recipient_user_id IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_alert_deliveries_alert_channels_channel_id",
                table: "alert_deliveries",
                column: "channel_id",
                principalTable: "alert_channels",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_alert_deliveries_alert_channels_channel_id",
                table: "alert_deliveries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_alert_deliveries_recipient",
                table: "alert_deliveries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_alert_deliveries_recipient",
                table: "alert_deliveries",
                sql: "(channel_id IS NOT NULL) <> (recipient_user_id IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "fk_alert_deliveries_alert_channels_channel_id",
                table: "alert_deliveries",
                column: "channel_id",
                principalTable: "alert_channels",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
