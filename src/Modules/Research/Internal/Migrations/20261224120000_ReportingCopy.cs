using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Research.Internal.Migrations
{
    /// <summary>
    /// The reporting copy (ADR 0033): <c>analytics.research_visit</c>, one de-identified row per arrival at every site, read by
    /// the read-only role of ADR 0032; the pseudonyms, which only the system role reads; and the refresh log.
    /// </summary>
    [DbContext(typeof(ResearchDbContext))]
    [Migration("20261224120000_ReportingCopy")]
    internal sealed class ReportingCopy : Migration
    {
        private const string AnalystRole = "triagehub_analyst";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("create schema if not exists research;");
            migrationBuilder.GrantSchemaToRuntimeRoles("research");
            migrationBuilder.Sql($"""
                create table research.pseudonym (
                  source_id uuid primary key,
                  kind text not null constraint ck_pseudonym_kind check (kind in ('visit', 'person')),
                  research_id uuid not null unique default gen_random_uuid());
                revoke all on research.pseudonym from {SiteIsolationMigrations.AppRole};
                revoke update, delete on research.pseudonym from {SiteIsolationMigrations.SystemRole};

                -- A vital as a number; anything else (blank, text, no triage) is null.
                create function research.vital(inputs jsonb, name text) returns numeric language sql immutable as $$
                  select case when jsonb_typeof(inputs -> name) = 'number' then (inputs ->> name)::numeric end $$;

                create table research.refresh_run (
                  id uuid primary key,
                  reason text not null constraint ck_refresh_run_reason check (reason in ('nightly', 'manual')),
                  requested_by uuid,
                  started_at timestamptz not null,
                  finished_at timestamptz not null,
                  row_count integer not null);
                create index ix_refresh_run_finished_at on research.refresh_run (finished_at);
                revoke insert, update, delete on research.refresh_run from {SiteIsolationMigrations.AppRole};
                revoke update, delete on research.refresh_run from {SiteIsolationMigrations.SystemRole};

                create table analytics.research_visit (
                  research_id uuid primary key,
                  person_id uuid not null,
                  site_id uuid not null,
                  day date not null,
                  week_start date not null,
                  arrived_at timestamptz not null,
                  period_index integer,
                  site_mode text,
                  mode_of_arrival text,
                  sex text,
                  age_band text,
                  brought_dead boolean not null,
                  unknown_patient boolean not null,
                  phone_reason_missing boolean not null,
                  triaged_at timestamptz,
                  received_at timestamptz,
                  respiratory_rate numeric,
                  spo2 numeric,
                  heart_rate numeric,
                  systolic_bp numeric,
                  temperature_c numeric,
                  temperature_not_measured boolean not null,
                  suggested_zone text,
                  zone text,
                  override_reason_missing boolean not null,
                  triage_count integer not null,
                  first_doctor_at timestamptz,
                  disposition text,
                  disposition_at timestamptz);
                create index ix_research_visit_site_day on analytics.research_visit (site_id, day);
                create index ix_research_visit_person on analytics.research_visit (person_id, arrived_at);
                revoke all on analytics.research_visit from {SiteIsolationMigrations.AppRole};
                """);
            migrationBuilder.EnableSiteIsolation("analytics", "research_visit");

            // The same missing-role rule as ADR 0032: an old local volume migrates, and the copy is then closed to everyone.
            migrationBuilder.Sql($"""
                do $do$
                begin
                  if not exists (select from pg_roles where rolname = '{AnalystRole}') then
                    raise warning 'Role {AnalystRole} is missing: nobody can read the reporting copy. Create the role, then migrate Research down, Ai down past DataAssistantViews, Ai up, Research up (or reset a local volume).';
                  else
                    grant select on analytics.research_visit to {AnalystRole};
                    create policy analyst_read on analytics.research_visit for select to {AnalystRole}
                      using (current_setting('app.scope', true) = 'all');
                  end if;
                end
                $do$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("drop table if exists analytics.research_visit; drop table research.refresh_run; drop table research.pseudonym; drop function research.vital(jsonb, text);");
            migrationBuilder.RevokeSchemaFromRuntimeRoles("research");
        }
    }
}
