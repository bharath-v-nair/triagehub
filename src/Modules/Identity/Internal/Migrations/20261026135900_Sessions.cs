using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Sessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "password_hash",
                schema: "identity",
                table: "staff",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "totp_secret",
                schema: "identity",
                table: "staff",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "device_enrolment",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "text", nullable: false),
                    label = table.Column<string>(type: "text", nullable: true),
                    code_hash = table.Column<string>(type: "text", nullable: false),
                    secret_hash = table.Column<string>(type: "text", nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_enrolment", x => x.id);
                    table.CheckConstraint("ck_device_enrolment_kind", "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop')");
                });

            migrationBuilder.CreateTable(
                name: "device_session",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shift_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    token_hash = table.Column<string>(type: "text", nullable: false),
                    pin_hash = table.Column<string>(type: "text", nullable: true),
                    pin_failures = table.Column<int>(type: "integer", nullable: false),
                    pin_blocked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    offline_public_key = table.Column<string>(type: "text", nullable: true),
                    last_activity_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_session", x => x.id);
                    table.ForeignKey(
                        name: "FK_device_session_device_device_id",
                        column: x => x.device_id,
                        principalSchema: "identity",
                        principalTable: "device",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_device_session_staff_staff_id",
                        column: x => x.staff_id,
                        principalSchema: "identity",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_device_credential_hash",
                schema: "identity",
                table: "device",
                column: "credential_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_device_enrolment_code_hash",
                schema: "identity",
                table: "device_enrolment",
                column: "code_hash");

            migrationBuilder.CreateIndex(
                name: "IX_device_session_device_id_staff_id",
                schema: "identity",
                table: "device_session",
                columns: new[] { "device_id", "staff_id" },
                unique: true,
                filter: "ended_at is null");

            migrationBuilder.CreateIndex(
                name: "IX_device_session_staff_id",
                schema: "identity",
                table: "device_session",
                column: "staff_id");

            migrationBuilder.CreateIndex(
                name: "IX_device_session_token_hash",
                schema: "identity",
                table: "device_session",
                column: "token_hash",
                unique: true);

            migrationBuilder.EnableSiteIsolation("identity", "device_session");
            migrationBuilder.EnableSiteIsolation("identity", "device_enrolment");

            // Enrolment codes and pairing requests are made and redeemed before any site scope exists, and only by the
            // system role; the app role has no business with them.
            migrationBuilder.Sql($"revoke all on identity.device_enrolment from {SiteIsolationMigrations.AppRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("identity", "device_enrolment");
            migrationBuilder.DisableSiteIsolation("identity", "device_session");

            migrationBuilder.DropTable(
                name: "device_enrolment",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "device_session",
                schema: "identity");

            migrationBuilder.DropIndex(
                name: "IX_device_credential_hash",
                schema: "identity",
                table: "device");

            migrationBuilder.DropColumn(
                name: "password_hash",
                schema: "identity",
                table: "staff");

            migrationBuilder.DropColumn(
                name: "totp_secret",
                schema: "identity",
                table: "staff");
        }
    }
}
