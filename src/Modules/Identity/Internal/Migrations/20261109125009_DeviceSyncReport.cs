using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <summary>What each device last reported about its unsent commands and storage (step 1.11, S7 live ops, N33).</summary>
    internal partial class DeviceSyncReport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "storage_persisted",
                schema: "identity",
                table: "device",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "sync_backlog",
                schema: "identity",
                table: "device",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sync_oldest_at",
                schema: "identity",
                table: "device",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sync_reported_at",
                schema: "identity",
                table: "device",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "storage_persisted",
                schema: "identity",
                table: "device");

            migrationBuilder.DropColumn(
                name: "sync_backlog",
                schema: "identity",
                table: "device");

            migrationBuilder.DropColumn(
                name: "sync_oldest_at",
                schema: "identity",
                table: "device");

            migrationBuilder.DropColumn(
                name: "sync_reported_at",
                schema: "identity",
                table: "device");
        }
    }
}
