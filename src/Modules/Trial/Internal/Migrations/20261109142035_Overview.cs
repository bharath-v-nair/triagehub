using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Trial.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Overview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "site_day_summary",
                schema: "trial",
                columns: table => new
                {
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    site_mode = table.Column<string>(type: "text", nullable: false),
                    arrivals = table.Column<int>(type: "integer", nullable: false),
                    triaged = table.Column<int>(type: "integer", nullable: false),
                    complete = table.Column<int>(type: "integer", nullable: false),
                    retriage_due = table.Column<int>(type: "integer", nullable: false),
                    retriage_on_time = table.Column<int>(type: "integer", nullable: false),
                    door_to_triage_minutes = table.Column<int[]>(type: "integer[]", nullable: false),
                    is_synthetic = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_site_day_summary", x => new { x.site_id, x.day });
                    table.CheckConstraint("ck_site_day_summary_counts", "triaged between 0 and arrivals and complete between 0 and arrivals and retriage_on_time between 0 and retriage_due");
                    table.CheckConstraint("ck_site_day_summary_mode", "site_mode in ('control', 'transition', 'triagehub', 'training')");
                    table.ForeignKey(
                        name: "FK_site_day_summary_site_site_id",
                        column: x => x.site_id,
                        principalSchema: "trial",
                        principalTable: "site",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "site_mode_period",
                schema: "trial",
                columns: table => new
                {
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_index = table.Column<int>(type: "integer", nullable: false),
                    planned_mode = table.Column<string>(type: "text", nullable: false),
                    planned_starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    planned_ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                    is_synthetic = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_site_mode_period", x => new { x.site_id, x.period_index });
                    table.CheckConstraint("ck_site_mode_period_dates", "planned_ends_on >= planned_starts_on");
                    table.CheckConstraint("ck_site_mode_period_mode", "planned_mode in ('control', 'transition', 'triagehub', 'training')");
                    table.ForeignKey(
                        name: "FK_site_mode_period_site_site_id",
                        column: x => x.site_id,
                        principalSchema: "trial",
                        principalTable: "site",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Site-scoped like every table with a site_id (ADR 0006); the runtime app role only reads them. The system
            // role writes them (the synthetic history now, a nightly rollup job later).
            foreach (var table in new[] { "site_mode_period", "site_day_summary" })
            {
                migrationBuilder.EnableSiteIsolation("trial", table);
                migrationBuilder.Sql($"revoke insert, update, delete on trial.{table} from {SiteIsolationMigrations.AppRole};");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "site_day_summary",
                schema: "trial");

            migrationBuilder.DropTable(
                name: "site_mode_period",
                schema: "trial");
        }
    }
}
