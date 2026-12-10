using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <summary>The step-up PIN confirmation for a death decision (ADR 0027 §2): one use, 2 minutes.</summary>
    internal partial class PinConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "pin_confirmed_at",
                schema: "identity",
                table: "device_session",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "pin_confirmed_at",
                schema: "identity",
                table: "device_session");
        }
    }
}
