using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Trial.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "trial");

            migrationBuilder.GrantSchemaToRuntimeRoles("trial");

            migrationBuilder.CreateTable(
                name: "site",
                schema: "trial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    district = table.Column<string>(type: "text", nullable: true),
                    is_lead = table.Column<bool>(type: "boolean", nullable: false),
                    beds = table.Column<int>(type: "integer", nullable: true),
                    op_volume_2023 = table.Column<int>(type: "integer", nullable: true),
                    timezone = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_site", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_site_code",
                schema: "trial",
                table: "site",
                column: "code",
                unique: true);

            // The site list is reference data: the runtime roles read it, only migrations and the seed change it.
            migrationBuilder.Sql($"revoke insert, update, delete on trial.site from {SiteIsolationMigrations.AppRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "site",
                schema: "trial");

            migrationBuilder.RevokeSchemaFromRuntimeRoles("trial");
        }
    }
}
