using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>
    /// ADR 0023 §6: the overview reads every triage of the trial by site and clinical time on each refresh; without this
    /// index that is a full scan. The partial index finds a stub row's merged copy by its stub id.
    /// </summary>
    internal partial class LoweringRateIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_triage_site_id_clinical_at",
                schema: "triage",
                table: "triage",
                columns: new[] { "site_id", "clinical_at" });

            migrationBuilder.CreateIndex(
                name: "IX_triage_site_id_stub_arrival_id",
                schema: "triage",
                table: "triage",
                columns: new[] { "site_id", "stub_arrival_id" },
                filter: "stub_arrival_id is not null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_triage_site_id_clinical_at",
                schema: "triage",
                table: "triage");

            migrationBuilder.DropIndex(
                name: "IX_triage_site_id_stub_arrival_id",
                schema: "triage",
                table: "triage");
        }
    }
}
