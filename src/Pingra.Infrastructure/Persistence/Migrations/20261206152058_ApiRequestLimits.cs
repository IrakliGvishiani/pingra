using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pingra.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ApiRequestLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "api_requests_per_minute",
                table: "plans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.UpdateData(
                table: "plans",
                keyColumn: "id",
                keyValue: new Guid("019ad0a8-0000-7000-8000-000000000101"),
                column: "api_requests_per_minute",
                value: 60);

            migrationBuilder.UpdateData(
                table: "plans",
                keyColumn: "id",
                keyValue: new Guid("019ad0a8-0000-7000-8000-000000000102"),
                column: "api_requests_per_minute",
                value: 600);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "api_requests_per_minute",
                table: "plans");
        }
    }
}
