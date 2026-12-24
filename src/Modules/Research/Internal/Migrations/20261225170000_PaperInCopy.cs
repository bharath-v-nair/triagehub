using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Research.Internal.Migrations
{
    /// <summary>The paper forms of the control period in the reporting copy (ADR 0045): where a row comes from, an arrival without a time, and the
    /// missing reasons (for a lowering, for no phone number) that are not known, because the form does not ask for them.</summary>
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
              alter column phone_reason_missing drop not null,
              add constraint ck_research_visit_arrival check (source = 'paper' or arrived_at is not null),
              add constraint ck_research_visit_reason check (case source when 'paper' then num_nonnulls(override_reason_missing, phone_reason_missing) = 0
                else num_nulls(override_reason_missing, phone_reason_missing) = 0 end);
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            -- The owner has no policy on this table: without this the delete would remove nothing, and say nothing.
            alter table analytics.research_visit no force row level security;
            delete from analytics.research_visit where source = 'paper';
            alter table analytics.research_visit force row level security;
            alter table analytics.research_visit
              drop constraint ck_research_visit_arrival, drop constraint ck_research_visit_reason,
              drop column source, drop column entries_differ,
              alter column arrived_at set not null, alter column override_reason_missing set not null, alter column phone_reason_missing set not null;
            """);
    }
}
