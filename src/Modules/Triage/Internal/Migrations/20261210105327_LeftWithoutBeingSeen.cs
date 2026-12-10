using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>
    /// Step W10 (ADR 0026): calls are counted on the arrival state and kept as append-only, site-isolated <c>patient_call</c> rows; a Left
    /// ED row says its kind, <c>after_decision</c> (every existing row) or <c>lwbs</c> (left without being seen, no disposition).
    /// </summary>
    internal partial class LeftWithoutBeingSeen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "triage",
                table: "ed_exit",
                type: "text",
                nullable: false,
                defaultValue: "after_decision");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_called_at",
                schema: "triage",
                table: "arrival_state",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_present_at",
                schema: "triage",
                table: "arrival_state",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "unanswered_calls",
                schema: "triage",
                table: "arrival_state",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "patient_call",
                schema: "triage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    counted = table.Column<bool>(type: "boolean", nullable: false),
                    by_staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    signature = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patient_call", x => x.id);
                    table.CheckConstraint("ck_patient_call_action", "action in ('called', 'still_here')");
                    table.CheckConstraint("ck_patient_call_role", "role in ('Nurse', 'Doctor')");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_ed_exit_kind",
                schema: "triage",
                table: "ed_exit",
                sql: "kind in ('after_decision', 'lwbs')");

            migrationBuilder.CreateIndex(
                name: "IX_patient_call_arrival_id_at",
                schema: "triage",
                table: "patient_call",
                columns: new[] { "arrival_id", "at" });

            migrationBuilder.EnableSiteIsolation("triage", "patient_call");
            migrationBuilder.Sql($"revoke update, delete on triage.patient_call from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("triage", "patient_call");
            migrationBuilder.DropTable(
                name: "patient_call",
                schema: "triage");

            migrationBuilder.DropCheckConstraint(
                name: "ck_ed_exit_kind",
                schema: "triage",
                table: "ed_exit");

            migrationBuilder.DropColumn(
                name: "kind",
                schema: "triage",
                table: "ed_exit");

            migrationBuilder.DropColumn(
                name: "last_called_at",
                schema: "triage",
                table: "arrival_state");

            migrationBuilder.DropColumn(
                name: "last_present_at",
                schema: "triage",
                table: "arrival_state");

            migrationBuilder.DropColumn(
                name: "unanswered_calls",
                schema: "triage",
                table: "arrival_state");
        }
    }
}
