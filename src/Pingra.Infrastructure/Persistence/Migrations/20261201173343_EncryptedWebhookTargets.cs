using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Encrypts nothing: the key is not available here, and no release could create channels before this one. If there is a webhook
    /// with a readable URL anyway, the constraint stops the migration instead of leaving it there.
    /// </summary>
    public partial class EncryptedWebhookTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "target_ciphertext",
                table: "alert_channels",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_alert_channels_target",
                table: "alert_channels",
                sql: "(type = 'Webhook') = (target_ciphertext IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_alert_channels_target",
                table: "alert_channels");

            migrationBuilder.DropColumn(
                name: "target_ciphertext",
                table: "alert_channels");
        }
    }
}
