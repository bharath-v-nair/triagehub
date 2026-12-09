using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>
    /// ADR 0023: a lowering reason is a code plus a note. Earlier rows are not updated (triages are append-only); they keep
    /// their joined <c>override_reason</c> text, which reports read through the same mapping as an older app's request.
    /// </summary>
    internal partial class LoweringReasonCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "override_note",
                schema: "triage",
                table: "triage",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "override_reason_code",
                schema: "triage",
                table: "triage",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_triage_override_reason_code",
                schema: "triage",
                table: "triage",
                sql: "override_reason_code in ('remeasured_normal', 'normal_for_patient', 'wrong_reading', 'doctor_advised', 'clinical_judgement', 'other')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_triage_override_reason_code",
                schema: "triage",
                table: "triage");

            migrationBuilder.DropColumn(
                name: "override_note",
                schema: "triage",
                table: "triage");

            migrationBuilder.DropColumn(
                name: "override_reason_code",
                schema: "triage",
                table: "triage");
        }
    }
}
