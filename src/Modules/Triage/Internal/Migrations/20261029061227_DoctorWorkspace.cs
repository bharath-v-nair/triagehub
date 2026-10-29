using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>The doctor's workspace (step 1.6c, ADR 0017): assessments, treatment entries and MLC events; site-isolated, append-only.</summary>
    internal partial class DoctorWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "doctor_assessment",
                schema: "triage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    findings = table.Column<string>(type: "jsonb", nullable: false),
                    provisional_diagnosis = table.Column<string>(type: "text", nullable: true),
                    performed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    doctor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supersedes_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amend_reason = table.Column<string>(type: "text", nullable: true),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    signature = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_doctor_assessment", x => x.id);
                    table.CheckConstraint("ck_doctor_assessment_kind", "kind in ('trauma', 'medical')");
                });

            migrationBuilder.CreateTable(
                name: "mlc_event",
                schema: "triage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    by_staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    signature = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mlc_event", x => x.id);
                    table.CheckConstraint("ck_mlc_event_action", "action in ('raised', 'confirmed', 'cleared')");
                    table.CheckConstraint("ck_mlc_event_status", "status in ('none', 'possible', 'confirmed', 'cleared')");
                });

            migrationBuilder.CreateTable(
                name: "treatment_entry",
                schema: "triage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    what = table.Column<string>(type: "text", nullable: false),
                    dose_route = table.Column<string>(type: "text", nullable: true),
                    given_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    given_by = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    amends_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amend_reason = table.Column<string>(type: "text", nullable: true),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    signature = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_treatment_entry", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_doctor_assessment_arrival_id_performed_at",
                schema: "triage",
                table: "doctor_assessment",
                columns: new[] { "arrival_id", "performed_at" });

            migrationBuilder.CreateIndex(
                name: "IX_mlc_event_arrival_id_at",
                schema: "triage",
                table: "mlc_event",
                columns: new[] { "arrival_id", "at" });

            migrationBuilder.CreateIndex(
                name: "IX_treatment_entry_arrival_id_given_at",
                schema: "triage",
                table: "treatment_entry",
                columns: new[] { "arrival_id", "given_at" });

            foreach (var table in new[] { "doctor_assessment", "treatment_entry", "mlc_event" })
            {
                migrationBuilder.EnableSiteIsolation("triage", table);
            }

            // Medico-legal records (ADR 0017): a correction is a new row; the application never changes or removes one.
            migrationBuilder.Sql($"""
                revoke update, delete on triage.doctor_assessment, triage.treatment_entry, triage.mlc_event
                  from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in new[] { "mlc_event", "treatment_entry", "doctor_assessment" })
            {
                migrationBuilder.DisableSiteIsolation("triage", table);
            }

            migrationBuilder.DropTable(
                name: "doctor_assessment",
                schema: "triage");

            migrationBuilder.DropTable(
                name: "mlc_event",
                schema: "triage");

            migrationBuilder.DropTable(
                name: "treatment_entry",
                schema: "triage");
        }
    }
}
