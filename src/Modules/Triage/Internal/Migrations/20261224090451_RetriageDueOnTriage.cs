using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class RetriageDueOnTriage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "retriage_due_at",
                schema: "triage",
                table: "triage",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "retriage_due_at",
                schema: "triage",
                table: "triage");
        }
    }
}
