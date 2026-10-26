using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "triage");

            migrationBuilder.GrantSchemaToRuntimeRoles("triage");

            migrationBuilder.CreateTable(
                name: "arrival_state",
                schema: "triage",
                columns: table => new
                {
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    current_zone = table.Column<string>(type: "text", nullable: true),
                    current_zone_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    next_retriage_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    stage = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    mlc_status = table.Column<string>(type: "text", nullable: false),
                    is_pregnant = table.Column<bool>(type: "boolean", nullable: false),
                    has_drug_allergy = table.Column<bool>(type: "boolean", nullable: false),
                    first_doctor_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    latest_triage_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_arrival_state", x => x.arrival_id);
                    table.CheckConstraint("ck_arrival_state_stage", "stage in ('registered', 'triaged', 'seen', 'closed')");
                    table.CheckConstraint("ck_arrival_state_status", "status in ('waiting', 'in_treatment', 'awaiting_death_confirmation', 'closed')");
                    table.CheckConstraint("ck_arrival_state_zone", "current_zone in ('red', 'yellow', 'green', 'black')");
                });

            migrationBuilder.CreateTable(
                name: "disposition",
                schema: "triage",
                columns: table => new
                {
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    doctor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    first_doctor_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "text", nullable: true),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    signature = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_disposition", x => x.arrival_id);
                    table.CheckConstraint("ck_disposition_kind", "kind in ('admitted_ward', 'admitted_icu', 'discharged', 'referred_higher_centre', 'lama_dama', 'absconded', 'died_in_ed', 'brought_dead', 'sent_to_op_fast_track')");
                });

            migrationBuilder.CreateTable(
                name: "triage",
                schema: "triage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<int>(type: "integer", nullable: false),
                    performed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    clinical_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    nurse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    editor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rule_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inputs = table.Column<string>(type: "jsonb", nullable: false),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    suggested_zone = table.Column<string>(type: "text", nullable: false),
                    fired_rules = table.Column<string>(type: "jsonb", nullable: false),
                    confirmed_zone = table.Column<string>(type: "text", nullable: false),
                    override_reason = table.Column<string>(type: "text", nullable: true),
                    server_zone = table.Column<string>(type: "text", nullable: true),
                    server_rule_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    server_result = table.Column<string>(type: "jsonb", nullable: false),
                    mismatch_flag = table.Column<bool>(type: "boolean", nullable: false),
                    offline = table.Column<bool>(type: "boolean", nullable: false),
                    stub_arrival_id = table.Column<Guid>(type: "uuid", nullable: true),
                    signature = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_triage", x => x.id);
                    table.CheckConstraint("ck_triage_confirmed_zone", "confirmed_zone in ('red', 'yellow', 'green')");
                    table.CheckConstraint("ck_triage_server_zone", "server_zone in ('red', 'yellow', 'green', 'incomplete')");
                    table.CheckConstraint("ck_triage_suggested_zone", "suggested_zone in ('red', 'yellow', 'green', 'incomplete')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_arrival_state_site_id_next_retriage_due_at",
                schema: "triage",
                table: "arrival_state",
                columns: new[] { "site_id", "next_retriage_due_at" },
                filter: "status <> 'closed'");

            migrationBuilder.CreateIndex(
                name: "IX_arrival_state_site_id_status_current_zone",
                schema: "triage",
                table: "arrival_state",
                columns: new[] { "site_id", "status", "current_zone" });

            migrationBuilder.CreateIndex(
                name: "IX_triage_site_id_arrival_id_seq",
                schema: "triage",
                table: "triage",
                columns: new[] { "site_id", "arrival_id", "seq" },
                unique: true);

            foreach (var table in new[] { "triage", "arrival_state", "disposition" })
            {
                migrationBuilder.EnableSiteIsolation("triage", table);
            }

            // Append-only (ADR 0005, ADR 0015 B7): a triage and a disposition are never changed or removed by the application.
            migrationBuilder.Sql($"""
                revoke update, delete on triage.triage, triage.disposition from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in new[] { "disposition", "arrival_state", "triage" })
            {
                migrationBuilder.DisableSiteIsolation("triage", table);
            }

            migrationBuilder.DropTable(
                name: "arrival_state",
                schema: "triage");

            migrationBuilder.DropTable(
                name: "disposition",
                schema: "triage");

            migrationBuilder.DropTable(
                name: "triage",
                schema: "triage");

            migrationBuilder.RevokeSchemaFromRuntimeRoles("triage");
        }
    }
}
