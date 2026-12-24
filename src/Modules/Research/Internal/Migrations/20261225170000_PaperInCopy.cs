using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Research.Internal.Migrations
{
    /// <summary>The paper forms of the control period in the reporting copy (ADR 0045): where a row comes from, an arrival without a time, and a
    /// missing reason for a lowering that is not known, because the form has no place for a reason.</summary>
    [DbContext(typeof(ResearchDbContext))]
    [Migration("20261225170000_PaperInCopy")]
    internal sealed class PaperInCopy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            set local lock_timeout = '10s';
            alter table analytics.research_visit
              add column source text not null default 'app' constraint ck_research_visit_source check (source in ('app', 'paper')),
              add column entries_differ boolean not null default false,
              alter column arrived_at drop not null,
              alter column override_reason_missing drop not null,
              add constraint ck_research_visit_arrival check (source = 'paper' or arrived_at is not null),
              add constraint ck_research_visit_reason check ((source = 'paper') = (override_reason_missing is null));
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            delete from analytics.research_visit where source = 'paper';
            alter table analytics.research_visit
              drop constraint ck_research_visit_arrival, drop constraint ck_research_visit_reason,
              drop column source, drop column entries_differ,
              alter column arrived_at set not null, alter column override_reason_missing set not null;
            """);
    }
}
