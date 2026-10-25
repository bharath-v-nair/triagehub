using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "identity");

            migrationBuilder.GrantSchemaToRuntimeRoles("identity");

            migrationBuilder.CreateTable(
                name: "device",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    label = table.Column<string>(type: "text", nullable: false),
                    credential_hash = table.Column<string>(type: "text", nullable: true),
                    enrolled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device", x => x.id);
                    table.CheckConstraint("ck_device_kind", "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop')");
                });

            migrationBuilder.CreateTable(
                name: "staff",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_name = table.Column<string>(type: "text", nullable: false),
                    display_name = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_staff", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "staff_role",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    valid_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    valid_to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_staff_role", x => x.id);
                    table.CheckConstraint("ck_staff_role_role", "role in ('DEO', 'Nurse', 'Doctor', 'HospitalManager', 'PI', 'Coordinator', 'ClinicalArchitect', 'Biostatistician', 'Analyst', 'FieldCoordinator', 'Admin')");
                    table.ForeignKey(
                        name: "FK_staff_role_staff_staff_id",
                        column: x => x.staff_id,
                        principalSchema: "identity",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_device_site_id",
                schema: "identity",
                table: "device",
                column: "site_id");

            migrationBuilder.CreateIndex(
                name: "IX_staff_user_name",
                schema: "identity",
                table: "staff",
                column: "user_name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_staff_role_site_id_role",
                schema: "identity",
                table: "staff_role",
                columns: new[] { "site_id", "role" });

            migrationBuilder.CreateIndex(
                name: "IX_staff_role_staff_id",
                schema: "identity",
                table: "staff_role",
                column: "staff_id");

            // Staff records have no site; the API reads them, only the system role (sign-in, seed, admin jobs) changes them.
            migrationBuilder.Sql($"revoke insert, update, delete on identity.staff from {SiteIsolationMigrations.AppRole};");

            migrationBuilder.EnableSiteIsolation("identity", "staff_role");
            migrationBuilder.EnableSiteIsolation("identity", "device");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("identity", "device");
            migrationBuilder.DisableSiteIsolation("identity", "staff_role");

            migrationBuilder.DropTable(
                name: "device",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "staff_role",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "staff",
                schema: "identity");

            migrationBuilder.RevokeSchemaFromRuntimeRoles("identity");
        }
    }
}
