using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Ai.Internal.Migrations
{
    /// <summary>
    /// The data assistant's log (ADR 0032): one row per question, per approved run and per weekly report. An 'ask' row is
    /// also the stored draft; a 'run' row is the approval and names it. Append-only and site-scoped. It keeps the SQL
    /// (no patient data) and never the question.
    /// </summary>
    [DbContext(typeof(AiDbContext))]
    [Migration("20261224090000_DataQueryLog")]
    internal sealed class DataQueryLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                create table ai.data_query (
                  id uuid primary key,
                  site_id uuid not null,
                  staff_id uuid not null,
                  at timestamptz not null,
                  step text not null constraint ck_data_query_step check (step in ('ask', 'run', 'report')),
                  draft_id uuid references ai.data_query (id),
                  outcome text not null constraint ck_data_query_outcome check (outcome in
                    ('drafted', 'cannot_answer', 'no_safe_query', 'ran', 'empty', 'timeout', 'failed', 'unavailable', 'off', 'over_budget')),
                  guard_code text,
                  sql text,
                  sql_sha256 text,
                  views text[] not null,
                  report_week integer,
                  prompt_version text,
                  call_id uuid,
                  row_count integer,
                  hidden_cells integer,
                  hidden_rows integer,
                  duration_ms integer not null,
                  constraint ck_data_query_draft check ((step = 'run') = (draft_id is not null)),
                  constraint ck_data_query_sql check (sql is not null or not (step = 'run' or outcome = 'drafted')));
                create index ix_data_query_site_at on ai.data_query (site_id, at);
                """);
            migrationBuilder.EnableSiteIsolation("ai", "data_query");
            migrationBuilder.Sql($"revoke update, delete on ai.data_query from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("drop table ai.data_query;");
    }
}
