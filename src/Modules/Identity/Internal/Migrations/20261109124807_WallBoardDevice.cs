using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class WallBoardDevice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_device_enrolment_kind",
                schema: "identity",
                table: "device_enrolment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_device_kind",
                schema: "identity",
                table: "device");

            migrationBuilder.AddCheckConstraint(
                name: "ck_device_enrolment_kind",
                schema: "identity",
                table: "device_enrolment",
                sql: "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop', 'wall_board')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_device_kind",
                schema: "identity",
                table: "device",
                sql: "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop', 'wall_board')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_device_enrolment_kind",
                schema: "identity",
                table: "device_enrolment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_device_kind",
                schema: "identity",
                table: "device");

            migrationBuilder.AddCheckConstraint(
                name: "ck_device_enrolment_kind",
                schema: "identity",
                table: "device_enrolment",
                sql: "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_device_kind",
                schema: "identity",
                table: "device",
                sql: "kind in ('tablet', 'desk', 'workstation', 'display', 'laptop')");
        }
    }
}
