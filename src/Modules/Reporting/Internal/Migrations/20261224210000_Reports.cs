using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Reporting.Internal.Migrations
{
    /// <summary>
    /// The stored reports (ADR 0040): a report is never changed; late data makes a new revision. Who opened or forwarded one is
    /// a row of its own. The runtime roles may only add, and only the system role may do that.
    /// </summary>
    [DbContext(typeof(ReportingDbContext))]
    [Migration("20261224210000_Reports")]
    internal sealed class Reports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("create schema if not exists reporting;");
            migrationBuilder.GrantSchemaToRuntimeRoles("reporting");
            migrationBuilder.Sql($"""
                create table reporting.report (
                  id uuid primary key,
                  kind text not null constraint ck_report_kind check (kind in ('daily', 'weekly', 'monthly', 'funder')),
                  site_id uuid,
                  period_from date not null,
                  period_to date not null,
                  revision integer not null check (revision > 0),
                  content jsonb not null,
                  sha256 text not null,
                  created_at timestamptz not null,
                  constraint ck_report_site check ((kind = 'funder') = (site_id is null)),
                  constraint ck_report_period check (period_to >= period_from),
                  constraint ux_report_revision unique nulls not distinct (kind, site_id, period_from, revision));
                create index ix_report_period on reporting.report (period_to desc);

                create table reporting.report_event (
                  id bigint generated always as identity primary key,
                  report_id uuid not null references reporting.report (id),
                  site_id uuid,
                  kind text not null constraint ck_report_event_kind check (kind in ('opened', 'forwarded')),
                  recipient text constraint ck_report_event_recipient check (recipient in ('dhs', 'dme', 'institution', 'funder')),
                  staff_id uuid not null,
                  staff_name text not null,
                  at timestamptz not null,
                  constraint ck_report_event_forwarded check ((kind = 'forwarded') = (recipient is not null)),
                  constraint ux_report_event_once unique nulls not distinct (report_id, kind, recipient, staff_id));

                -- One row for each finished look for reports to make; the time of the last one says whether the next is due.
                create table reporting.run (
                  id bigint generated always as identity primary key,
                  finished_at timestamptz not null,
                  made integer not null);

                create function reporting.refuse_change() returns trigger language plpgsql as $$
                  begin raise exception 'a report is never changed or removed'; end $$;
                create trigger locked before update or delete or truncate on reporting.report for each statement execute function reporting.refuse_change();
                create trigger locked before update or delete or truncate on reporting.report_event for each statement execute function reporting.refuse_change();

                revoke insert, update, delete on reporting.report, reporting.report_event from {SiteIsolationMigrations.AppRole};
                revoke update, delete on reporting.report, reporting.report_event, reporting.run from {SiteIsolationMigrations.SystemRole};
                revoke all on reporting.run from {SiteIsolationMigrations.AppRole};
                """);
            migrationBuilder.EnableSiteIsolation("reporting", "report");
            migrationBuilder.EnableSiteIsolation("reporting", "report_event");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                drop table reporting.run, reporting.report_event, reporting.report;
                drop function reporting.refuse_change();
                """);
            migrationBuilder.RevokeSchemaFromRuntimeRoles("reporting");
            migrationBuilder.Sql("drop schema reporting;");
        }
    }
}
