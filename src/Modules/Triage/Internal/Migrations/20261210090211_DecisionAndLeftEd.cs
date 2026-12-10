using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>
    /// Step W9 (ADR 0025): the disposition is the doctor's decision (<c>decided</c>); a separate Left ED row (site-isolated, append-only)
    /// closes the arrival. Every disposition before this step was decision and exit at once, so each gets its Left ED row at its own time.
    /// </summary>
    internal partial class DecisionAndLeftEd : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_arrival_state_stage",
                schema: "triage",
                table: "arrival_state");

            migrationBuilder.DropCheckConstraint(
                name: "ck_arrival_state_status",
                schema: "triage",
                table: "arrival_state");

            migrationBuilder.CreateTable(
                name: "ed_exit",
                schema: "triage",
                columns: table => new
                {
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_by_role = table.Column<string>(type: "text", nullable: false),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    signature = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ed_exit", x => x.arrival_id);
                    table.CheckConstraint("ck_ed_exit_role", "recorded_by_role in ('Nurse', 'Doctor')");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_arrival_state_stage",
                schema: "triage",
                table: "arrival_state",
                sql: "stage in ('registered', 'triaged', 'seen', 'decided', 'closed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_arrival_state_status",
                schema: "triage",
                table: "arrival_state",
                sql: "status in ('waiting', 'in_treatment', 'awaiting_death_confirmation', 'decided', 'closed')");

            // The backfill runs as the owner, which forced row-level security shows no rows: lift the force on disposition for this one
            // statement (inside the migration's transaction), before ed_exit is isolated.
            migrationBuilder.Sql("""
                alter table triage.disposition no force row level security;
                insert into triage.ed_exit (arrival_id, site_id, at, received_at, recorded_by, recorded_by_role, validation_flags, signature)
                select arrival_id, site_id, at, received_at, doctor_id, 'Doctor', '{migrated_combined_disposition}', signature from triage.disposition;
                alter table triage.disposition force row level security;
                """);
            migrationBuilder.EnableSiteIsolation("triage", "ed_exit");
            migrationBuilder.Sql($"revoke update, delete on triage.ed_exit from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("triage", "ed_exit");
            migrationBuilder.DropTable(
                name: "ed_exit",
                schema: "triage");

            // Before this step a disposition closed the arrival.
            migrationBuilder.Sql("""
                alter table triage.arrival_state no force row level security;
                update triage.arrival_state set status = 'closed', stage = 'closed' where status = 'decided' or stage = 'decided';
                alter table triage.arrival_state force row level security;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_arrival_state_stage",
                schema: "triage",
                table: "arrival_state");

            migrationBuilder.DropCheckConstraint(
                name: "ck_arrival_state_status",
                schema: "triage",
                table: "arrival_state");

            migrationBuilder.AddCheckConstraint(
                name: "ck_arrival_state_stage",
                schema: "triage",
                table: "arrival_state",
                sql: "stage in ('registered', 'triaged', 'seen', 'closed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_arrival_state_status",
                schema: "triage",
                table: "arrival_state",
                sql: "status in ('waiting', 'in_treatment', 'awaiting_death_confirmation', 'closed')");
        }
    }
}
