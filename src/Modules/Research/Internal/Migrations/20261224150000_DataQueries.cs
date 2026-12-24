using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Research.Internal.Migrations
{
    /// <summary>
    /// Data queries (ADR 0033): a question to a site about one record, its answer and its close. Site staff read and answer their
    /// own site's rows through row-level security; only the system role raises, returns and closes. A closed answer is applied to
    /// the reporting copy, never to a clinical table.
    /// </summary>
    [DbContext(typeof(ResearchDbContext))]
    [Migration("20261224150000_DataQueries")]
    internal sealed class DataQueries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                -- The first triage of a visit by clinical time, among those received up to a time. Same order as the reporting copy.
                create function research.first_triage(visit uuid, received_until timestamptz) returns uuid language sql stable as $f$
                  select t.id from research.pseudonym p
                    join registration.arrival a on a.id = p.source_id
                    join triage.triage t on t.site_id = a.site_id and t.arrival_id = a.id
                   where p.research_id = visit and t.received_at <= received_until
                   order by t.clinical_at, t.seq limit 1
                $f$;

                create table research.data_query (
                  id uuid primary key,
                  site_id uuid not null,
                  research_id uuid not null,
                  triage_id uuid,
                  check_code text not null,
                  field text not null,
                  old_value text,
                  question text not null constraint ck_data_query_question check (char_length(question) between 1 and 300),
                  status text not null constraint ck_data_query_status check (status in ('open', 'answered', 'closed')),
                  raised_by uuid not null,
                  raised_at timestamptz not null,
                  answer text constraint ck_data_query_answer check (answer in ('corrected', 'confirmed', 'not_available', 'duplicate')),
                  new_value text,
                  answered_by uuid,
                  answered_at timestamptz,
                  closed_by uuid,
                  closed_at timestamptz,
                  constraint ck_data_query_new_value check ((answer = 'corrected') = (new_value is not null) or answer is null and new_value is null),
                  constraint ck_data_query_answered check (status = 'open' or answer is not null and answered_by is not null and answered_at is not null),
                  constraint ck_data_query_closed check ((status = 'closed') = (closed_by is not null and closed_at is not null)));
                create unique index ux_data_query_unfinished on research.data_query (research_id, check_code) where status <> 'closed';
                create index ix_data_query_site_status on research.data_query (site_id, status);
                revoke all on research.data_query from {SiteIsolationMigrations.AppRole};
                grant select, update (status, answer, new_value, answered_by, answered_at) on research.data_query to {SiteIsolationMigrations.AppRole};
                revoke delete on research.data_query from {SiteIsolationMigrations.SystemRole};

                alter table analytics.research_visit
                  add column duplicate_confirmed boolean not null default false,
                  add column resolved_checks text[] not null default array[]::text[];
                """);
            migrationBuilder.EnableSiteIsolation("research", "data_query");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table if exists analytics.research_visit drop column duplicate_confirmed, drop column resolved_checks;
            drop table research.data_query;
            drop function research.first_triage;
            """);
    }
}
