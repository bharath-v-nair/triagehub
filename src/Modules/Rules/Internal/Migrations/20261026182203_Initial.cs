using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Rules.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "rules");

            migrationBuilder.GrantSchemaToRuntimeRoles("rules");

            migrationBuilder.CreateTable(
                name: "rule_version",
                schema: "rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_set = table.Column<string>(type: "text", nullable: false),
                    version_no = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    definition = table.Column<string>(type: "jsonb", nullable: false),
                    retriage_minutes = table.Column<string>(type: "jsonb", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rule_version", x => x.id);
                    table.CheckConstraint("ck_rule_version_status", "status in ('draft', 'published', 'retired')");
                });

            migrationBuilder.CreateTable(
                name: "site_rule_rollout",
                schema: "rules",
                columns: table => new
                {
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    effective_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_site_rule_rollout", x => new { x.site_id, x.rule_version_id });
                    table.ForeignKey(
                        name: "FK_site_rule_rollout_rule_version_rule_version_id",
                        column: x => x.rule_version_id,
                        principalSchema: "rules",
                        principalTable: "rule_version",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rule_version_rule_set_version_no",
                schema: "rules",
                table: "rule_version",
                columns: new[] { "rule_set", "version_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_site_rule_rollout_rule_version_id",
                schema: "rules",
                table: "site_rule_rollout",
                column: "rule_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_site_rule_rollout_site_id_effective_from",
                schema: "rules",
                table: "site_rule_rollout",
                columns: new[] { "site_id", "effective_from" });

            migrationBuilder.EnableSiteIsolation("rules", "site_rule_rollout");

            // Versions are immutable once published (ADR 0007); Phase 1 has no workbench, so the runtime roles only read them,
            // and only the system role (seed, deployment) rolls a version out.
            // Version 1 is the G.O. form (ADR 0015 B2), taken byte for byte from rules/v1/rule-set.json.
            migrationBuilder.Sql($"""
                revoke insert, update, delete on rules.rule_version from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};
                revoke insert, update, delete on rules.site_rule_rollout from {SiteIsolationMigrations.AppRole};
                insert into rules.rule_version (id, rule_set, version_no, status, definition, retriage_minutes, published_at)
                select '{RulesDbContext.Version1}', d->>'ruleSet', (d->>'versionNo')::integer, 'published', d, d->'retriageMinutes', '2026-10-26T00:00:00Z'
                  from (select $rule_set${Version1Json()}$rule_set$::jsonb as d) as v1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("rules", "site_rule_rollout");

            migrationBuilder.DropTable(
                name: "site_rule_rollout",
                schema: "rules");

            migrationBuilder.DropTable(
                name: "rule_version",
                schema: "rules");

            migrationBuilder.RevokeSchemaFromRuntimeRoles("rules");
        }

        private static string Version1Json()
        {
            using var stream = typeof(RulesDbContext).Assembly.GetManifestResourceStream("rules/v1/rule-set.json")!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
