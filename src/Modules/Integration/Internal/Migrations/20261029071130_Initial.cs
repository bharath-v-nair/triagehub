using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Integration.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "integration");

            migrationBuilder.GrantSchemaToRuntimeRoles("integration");

            migrationBuilder.CreateTable(
                name: "ehealth_visit_summary",
                schema: "integration",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    uhid = table.Column<string>(type: "text", nullable: true),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    queued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    adapter_ref = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ehealth_visit_summary", x => x.id);
                    table.CheckConstraint("ck_ehealth_visit_summary_status", "status in ('queued', 'sent', 'failed', 'uhid_pending')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ehealth_visit_summary_arrival_id",
                schema: "integration",
                table: "ehealth_visit_summary",
                column: "arrival_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ehealth_visit_summary_status_next_attempt_at",
                schema: "integration",
                table: "ehealth_visit_summary",
                columns: new[] { "status", "next_attempt_at" });

            migrationBuilder.EnableSiteIsolation("integration", "ehealth_visit_summary");

            // A visit summary is never dropped (LLD §4.9): a failed one stays until it is sent.
            migrationBuilder.Sql($"revoke delete on integration.ehealth_visit_summary from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("integration", "ehealth_visit_summary");

            migrationBuilder.DropTable(
                name: "ehealth_visit_summary",
                schema: "integration");

            migrationBuilder.RevokeSchemaFromRuntimeRoles("integration");
        }
    }
}
