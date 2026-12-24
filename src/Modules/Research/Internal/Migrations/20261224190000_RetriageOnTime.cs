using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Research.Internal.Migrations
{
    /// <summary>The re-triages of each visit that came due, and those done by then. Empty until the next refresh, which makes every row again.</summary>
    [DbContext(typeof(ResearchDbContext))]
    [Migration("20261224190000_RetriageOnTime")]
    internal sealed class RetriageOnTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            -- A refresh in progress holds the table: a long one fails the deploy, and readers do not queue behind the wait.
            set local lock_timeout = '10s';
            alter table analytics.research_visit
              add column retriage_due integer,
              add column retriage_on_time integer,
              add constraint ck_research_visit_retriage check (retriage_on_time between 0 and retriage_due and (retriage_due is null) = (retriage_on_time is null));
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("alter table analytics.research_visit drop column retriage_due, drop column retriage_on_time;");
    }
}
