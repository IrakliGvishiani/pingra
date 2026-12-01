using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelTestRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "test_requested_at",
                table: "alert_channels",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "test_requested_at",
                table: "alert_channels");
        }
    }
}
