using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Trial.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class TrainingMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "network_check",
                schema: "trial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<int>(type: "integer", nullable: false),
                    p95_ms = table.Column<int>(type: "integer", nullable: true),
                    passed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_network_check", x => x.id);
                    table.CheckConstraint("ck_network_check_counts", "sent > 0 and failed between 0 and sent and p95_ms >= 0");
                    table.ForeignKey(
                        name: "FK_network_check_site_site_id",
                        column: x => x.site_id,
                        principalSchema: "trial",
                        principalTable: "site",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "practice_attempt",
                schema: "trial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<string>(type: "text", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    rule_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    expected_zone = table.Column<string>(type: "text", nullable: false),
                    chosen_zone = table.Column<string>(type: "text", nullable: false),
                    wrong_fields = table.Column<string[]>(type: "text[]", nullable: false),
                    passed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_practice_attempt", x => x.id);
                    table.CheckConstraint("ck_practice_attempt_passed", "passed = (chosen_zone = expected_zone and cardinality(wrong_fields) = 0)");
                    table.CheckConstraint("ck_practice_attempt_zones", "expected_zone in ('red', 'yellow', 'green') and chosen_zone in ('red', 'yellow', 'green')");
                    table.ForeignKey(
                        name: "FK_practice_attempt_site_site_id",
                        column: x => x.site_id,
                        principalSchema: "trial",
                        principalTable: "site",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_network_check_site_id_device_id_at",
                schema: "trial",
                table: "network_check",
                columns: new[] { "site_id", "device_id", "at" });

            migrationBuilder.CreateIndex(
                name: "IX_practice_attempt_site_id_staff_id",
                schema: "trial",
                table: "practice_attempt",
                columns: new[] { "site_id", "staff_id" });

            // Append-only (ADR 0043): a hospital's own staff add rows; nobody edits or removes one.
            foreach (var table in new[] { "practice_attempt", "network_check" })
            {
                migrationBuilder.EnableSiteIsolation("trial", table);
                migrationBuilder.Sql($"revoke update, delete on trial.{table} from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "network_check",
                schema: "trial");

            migrationBuilder.DropTable(
                name: "practice_attempt",
                schema: "trial");
        }
    }
}
