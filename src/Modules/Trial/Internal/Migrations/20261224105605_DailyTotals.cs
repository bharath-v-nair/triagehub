using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Trial.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class DailyTotals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "site_mode",
                schema: "trial",
                table: "site_day_summary",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<bool>(
                name: "is_counted",
                schema: "trial",
                table: "site_day_summary",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_counted",
                schema: "trial",
                table: "site_day_summary");

            migrationBuilder.AlterColumn<string>(
                name: "site_mode",
                schema: "trial",
                table: "site_day_summary",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
