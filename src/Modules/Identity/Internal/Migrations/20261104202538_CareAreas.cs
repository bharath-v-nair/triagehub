using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <summary>The care-area setting on devices and enrolment codes (step U6a, ADR 0020 §2); null means "not set" (shows everything).</summary>
    internal partial class CareAreas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "care_areas",
                schema: "identity",
                table: "device_enrolment",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "care_areas",
                schema: "identity",
                table: "device",
                type: "text[]",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "care_areas",
                schema: "identity",
                table: "device_enrolment");

            migrationBuilder.DropColumn(
                name: "care_areas",
                schema: "identity",
                table: "device");
        }
    }
}
