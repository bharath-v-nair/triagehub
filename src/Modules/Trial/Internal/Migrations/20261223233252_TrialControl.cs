using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Trial.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class TrialControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "schedule_change",
                schema: "trial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    from_date = table.Column<DateOnly>(type: "date", nullable: true),
                    to_date = table.Column<DateOnly>(type: "date", nullable: false),
                    reason_code = table.Column<string>(type: "text", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_name = table.Column<string>(type: "text", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by_name = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_schedule_change", x => x.id);
                    table.CheckConstraint("ck_schedule_change_decided", "(status = 'pending') = (decided_at is null) and (decided_at is null) = (decided_by is null)");
                    table.CheckConstraint("ck_schedule_change_kind", "kind in ('plan', 'actual')");
                    table.CheckConstraint("ck_schedule_change_note", "char_length(note) <= 300 and (reason_code <> 'other' or note is not null)");
                    table.CheckConstraint("ck_schedule_change_reason", "reason_code in ('as_planned', 'site_not_ready', 'training_incomplete', 'staff_shortage', 'technical_problem', 'approval_delay', 'date_correction', 'other')");
                    table.CheckConstraint("ck_schedule_change_second_person", "case status when 'pending' then true when 'withdrawn' then decided_by = requested_by else decided_by <> requested_by end");
                    table.CheckConstraint("ck_schedule_change_status", "status in ('pending', 'approved', 'rejected', 'withdrawn')");
                    table.ForeignKey(
                        name: "FK_schedule_change_site_site_id",
                        column: x => x.site_id,
                        principalSchema: "trial",
                        principalTable: "site",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_schedule_change_pending",
                schema: "trial",
                table: "schedule_change",
                columns: new[] { "site_id", "kind" },
                unique: true,
                filter: "status = 'pending'");

            // Read by the app role, written only by the system role after the endpoint's role check (ADR 0034). What was decided
            // stays: no role deletes a change, and a decided one no longer changes.
            migrationBuilder.EnableSiteIsolation("trial", "schedule_change");
            migrationBuilder.Sql($"""
                revoke insert, update, delete on trial.schedule_change from {SiteIsolationMigrations.AppRole};
                revoke delete on trial.schedule_change from {SiteIsolationMigrations.SystemRole};
                create function trial.keep_decided_change() returns trigger language plpgsql as $$
                begin
                  if old.status <> 'pending' or (old.site_id, old.kind, old.to_date, old.reason_code, old.requested_by, old.requested_at)
                     is distinct from (new.site_id, new.kind, new.to_date, new.reason_code, new.requested_by, new.requested_at) then
                    raise exception 'A schedule change is decided once and never edited' using errcode = 'restrict_violation';
                  end if;
                  return new;
                end $$;
                create trigger keep_decided_change before update on trial.schedule_change
                  for each row execute function trial.keep_decided_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "schedule_change",
                schema: "trial");
            migrationBuilder.Sql("drop function trial.keep_decided_change();");
        }
    }
}
