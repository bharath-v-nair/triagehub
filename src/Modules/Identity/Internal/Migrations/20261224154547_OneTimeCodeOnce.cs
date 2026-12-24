using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class OneTimeCodeOnce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "totp_step",
                schema: "identity",
                table: "staff",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "totp_step",
                schema: "identity",
                table: "staff");
        }
    }
}
