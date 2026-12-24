using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Trial.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class SiteReadiness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "readiness_decision",
                schema: "trial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ready = table.Column<bool>(type: "boolean", nullable: false),
                    open_facts = table.Column<string[]>(type: "text[]", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_by_name = table.Column<string>(type: "text", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_readiness_decision", x => x.id);
                    table.CheckConstraint("ck_readiness_decision_note", "char_length(note) <= 300 and (not ready or cardinality(open_facts) = 0 or note is not null)");
                    table.ForeignKey(
                        name: "FK_readiness_decision_site_site_id",
                        column: x => x.site_id,
                        principalSchema: "trial",
                        principalTable: "site",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_readiness_decision_site_id_decided_at",
                schema: "trial",
                table: "readiness_decision",
                columns: new[] { "site_id", "decided_at" });

            // As trial.schedule_change (ADR 0034): the app role reads, the system role adds after the endpoint's role check, and nobody edits.
            migrationBuilder.EnableSiteIsolation("trial", "readiness_decision");
            migrationBuilder.Sql($"""
                revoke insert, update, delete on trial.readiness_decision from {SiteIsolationMigrations.AppRole};
                revoke update, delete on trial.readiness_decision from {SiteIsolationMigrations.SystemRole};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "readiness_decision",
                schema: "trial");
        }
    }
}
