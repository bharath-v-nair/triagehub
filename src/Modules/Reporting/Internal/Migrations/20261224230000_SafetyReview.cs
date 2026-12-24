using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Reporting.Internal.Migrations
{
    /// <summary>
    /// The safety review (ADR 0041): a case is found once and never changed; what people wrote and decided about it is a row of
    /// its own, and the last one gives the status. The runtime roles may only add, and only the system role may do that.
    /// </summary>
    [DbContext(typeof(ReportingDbContext))]
    [Migration("20261224230000_SafetyReview")]
    internal sealed class SafetyReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                create table reporting.safety_case (
                  id uuid primary key,
                  site_id uuid not null,
                  kind text not null constraint ck_safety_case_kind check (kind in ('red_lowered', 'no_reason', 'under_triage', 'long_delay', 'incident')),
                  sign text not null,
                  -- The row the case was found in: a triage, an arrival or a sync conflict. Written by a person: the case itself.
                  source_id uuid not null,
                  arrival_id uuid,
                  occurred_at timestamptz not null,
                  found_at timestamptz not null,
                  facts jsonb not null,
                  constraint ux_safety_case_source unique (sign, source_id));
                create index ix_safety_case_at on reporting.safety_case (occurred_at desc);

                create table reporting.safety_note (
                  id bigint generated always as identity primary key,
                  case_id uuid not null references reporting.safety_case (id),
                  site_id uuid not null,
                  kind text not null constraint ck_safety_note_kind check (kind in ('comment', 'reviewing', 'closed', 'reopened')),
                  finding text constraint ck_safety_note_finding check (finding in ('care_correct', 'process', 'training', 'rule', 'system', 'record_wrong')),
                  body text constraint ck_safety_note_body check (length(body) between 1 and 1000),
                  staff_id uuid not null,
                  staff_name text not null,
                  at timestamptz not null,
                  constraint ck_safety_note_closed check ((kind = 'closed') = (finding is not null)),
                  constraint ck_safety_note_text check (kind = 'reviewing' or body is not null));
                create index ix_safety_note_case on reporting.safety_note (case_id, id);

                create function reporting.refuse_safety_change() returns trigger language plpgsql as $$
                  begin raise exception 'a safety case and its notes are never changed or removed'; end $$;
                create trigger locked before update or delete or truncate on reporting.safety_case for each statement execute function reporting.refuse_safety_change();
                create trigger locked before update or delete or truncate on reporting.safety_note for each statement execute function reporting.refuse_safety_change();

                revoke insert, update, delete on reporting.safety_case, reporting.safety_note from {SiteIsolationMigrations.AppRole};
                revoke update, delete on reporting.safety_case, reporting.safety_note from {SiteIsolationMigrations.SystemRole};
                """);
            migrationBuilder.EnableSiteIsolation("reporting", "safety_case");
            migrationBuilder.EnableSiteIsolation("reporting", "safety_note");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("""
                drop table reporting.safety_note, reporting.safety_case;
                drop function reporting.refuse_safety_change();
                """);
    }
}
