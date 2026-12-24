using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class ToolToken : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "tool_names",
                schema: "identity",
                table: "device_session",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "tool_token_expires_at",
                schema: "identity",
                table: "device_session",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tool_token_hash",
                schema: "identity",
                table: "device_session",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_device_session_tool_token_hash",
                schema: "identity",
                table: "device_session",
                column: "tool_token_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_device_session_tool_token_hash",
                schema: "identity",
                table: "device_session");

            migrationBuilder.DropColumn(
                name: "tool_names",
                schema: "identity",
                table: "device_session");

            migrationBuilder.DropColumn(
                name: "tool_token_expires_at",
                schema: "identity",
                table: "device_session");

            migrationBuilder.DropColumn(
                name: "tool_token_hash",
                schema: "identity",
                table: "device_session");
        }
    }
}
