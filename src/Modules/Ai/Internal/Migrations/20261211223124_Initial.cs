using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Ai.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "ai");

            migrationBuilder.GrantSchemaToRuntimeRoles("ai");

            migrationBuilder.CreateTable(
                name: "call",
                schema: "ai",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature = table.Column<string>(type: "text", nullable: false),
                    prompt_version = table.Column<string>(type: "text", nullable: false),
                    model = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    estimated_cost_usd = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    fields = table.Column<string[]>(type: "text[]", nullable: false),
                    duration_ms = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_call", x => x.id);
                    table.CheckConstraint("ck_call_outcome", "outcome in ('suggested', 'fallback', 'off', 'over_budget')");
                });

            migrationBuilder.CreateTable(
                name: "feature_switch",
                schema: "ai",
                columns: table => new
                {
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature = table.Column<string>(type: "text", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_feature_switch", x => new { x.site_id, x.feature });
                });

            migrationBuilder.CreateTable(
                name: "suggestion_review",
                schema: "ai",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    call_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature = table.Column<string>(type: "text", nullable: false),
                    field = table.Column<string>(type: "text", nullable: false),
                    decision = table.Column<string>(type: "text", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_suggestion_review", x => x.id);
                    table.CheckConstraint("ck_suggestion_review_decision", "decision in ('accepted', 'edited', 'rejected')");
                    table.ForeignKey(
                        name: "FK_suggestion_review_call_call_id",
                        column: x => x.call_id,
                        principalSchema: "ai",
                        principalTable: "call",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_call_site_id_feature_started_at",
                schema: "ai",
                table: "call",
                columns: new[] { "site_id", "feature", "started_at" });

            migrationBuilder.CreateIndex(
                name: "IX_call_staff_id_feature_started_at",
                schema: "ai",
                table: "call",
                columns: new[] { "staff_id", "feature", "started_at" });

            migrationBuilder.CreateIndex(
                name: "IX_suggestion_review_call_id_field",
                schema: "ai",
                table: "suggestion_review",
                columns: new[] { "call_id", "field" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_suggestion_review_site_id_feature_reviewed_at",
                schema: "ai",
                table: "suggestion_review",
                columns: new[] { "site_id", "feature", "reviewed_at" });

            migrationBuilder.EnableSiteIsolation("ai", "call");
            migrationBuilder.EnableSiteIsolation("ai", "suggestion_review");
            migrationBuilder.EnableSiteIsolation("ai", "feature_switch");

            // The call log and the ledger are append-only: what the model said and what staff did with it are never rewritten.
            migrationBuilder.Sql($"revoke update, delete on ai.call, ai.suggestion_review from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("ai", "feature_switch");
            migrationBuilder.DisableSiteIsolation("ai", "suggestion_review");
            migrationBuilder.DisableSiteIsolation("ai", "call");

            migrationBuilder.DropTable(
                name: "feature_switch",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "suggestion_review",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "call",
                schema: "ai");

            migrationBuilder.RevokeSchemaFromRuntimeRoles("ai");
        }
    }
}
