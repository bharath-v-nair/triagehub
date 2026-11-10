using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>
    /// Step R1 (ADR 0022 §2): a nurse or a doctor triages. <c>nurse_id</c> becomes the role-neutral <c>triaged_by</c>, and
    /// <c>triaged_by_role</c> records the role; every earlier triage was a nurse's, so existing rows become <c>Nurse</c>. The
    /// default only fills those rows (no row is updated, so append-only holds); a new triage must state its role.
    /// </summary>
    internal partial class TriagedByRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "nurse_id",
                schema: "triage",
                table: "triage",
                newName: "triaged_by");

            migrationBuilder.AddColumn<string>(
                name: "triaged_by_role",
                schema: "triage",
                table: "triage",
                type: "text",
                nullable: false,
                defaultValue: "Nurse");

            migrationBuilder.Sql("alter table triage.triage alter column triaged_by_role drop default;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_triage_triaged_by_role",
                schema: "triage",
                table: "triage",
                sql: "triaged_by_role in ('Nurse', 'Doctor')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rolling back drops the role: a doctor's triage then reads as an author id with no role.
            migrationBuilder.DropCheckConstraint(
                name: "ck_triage_triaged_by_role",
                schema: "triage",
                table: "triage");

            migrationBuilder.DropColumn(
                name: "triaged_by_role",
                schema: "triage",
                table: "triage");

            migrationBuilder.RenameColumn(
                name: "triaged_by",
                schema: "triage",
                table: "triage",
                newName: "nurse_id");
        }
    }
}
