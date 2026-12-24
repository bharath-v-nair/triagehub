using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Registration.Internal.Migrations
{
    /// <summary>For the reads of one site and a time span: the dashboard, the reports and the safety review (ADR 0039).</summary>
    [DbContext(typeof(RegistrationDbContext))]
    [Migration("20261224205000_ArrivalTimeIndex")]
    internal sealed class ArrivalTimeIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("create index ix_arrival_site_arrived_at on registration.arrival (site_id, arrived_at);");

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("drop index registration.ix_arrival_site_arrived_at;");
    }
}
