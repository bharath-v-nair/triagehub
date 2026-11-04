using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>Step U6a (ADR 0020 §3, §5): doctor contact entered for a named doctor (site-isolated, append-only), the responsible doctor, the re-triage remark.</summary>
    internal partial class DoctorContact : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "remark",
                schema: "triage",
                table: "triage",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "responsible_doctor_id",
                schema: "triage",
                table: "arrival_state",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "doctor_contact",
                schema: "triage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    doctor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    performed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    entered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    entered_by = table.Column<Guid>(type: "uuid", nullable: false),
                    entered_by_role = table.Column<string>(type: "text", nullable: false),
                    amends_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amend_reason = table.Column<string>(type: "text", nullable: true),
                    applied = table.Column<bool>(type: "boolean", nullable: false),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    signature = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_doctor_contact", x => x.id);
                    table.CheckConstraint("ck_doctor_contact_role", "entered_by_role in ('Nurse', 'Doctor')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_doctor_contact_arrival_id_received_at",
                schema: "triage",
                table: "doctor_contact",
                columns: new[] { "arrival_id", "received_at" });

            migrationBuilder.EnableSiteIsolation("triage", "doctor_contact");

            // An attributed record of who saw the patient when (hazard H27): a correction is a new row; the application never changes or removes one.
            migrationBuilder.Sql($"revoke update, delete on triage.doctor_contact from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("triage", "doctor_contact");

            migrationBuilder.DropTable(
                name: "doctor_contact",
                schema: "triage");

            migrationBuilder.DropColumn(
                name: "remark",
                schema: "triage",
                table: "triage");

            migrationBuilder.DropColumn(
                name: "responsible_doctor_id",
                schema: "triage",
                table: "arrival_state");
        }
    }
}
