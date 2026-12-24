using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Research.Internal.Migrations
{
    /// <summary>
    /// Data freezes (ADR 0033 §9): the files themselves, compressed, with their row counts and SHA-256, and the download log.
    /// Insert only: the system role has no other right, and a trigger refuses a change by anyone, the owner included.
    /// </summary>
    [DbContext(typeof(ResearchDbContext))]
    [Migration("20261224180000_Freezes")]
    internal sealed class Freezes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            create table research.freeze (
              id uuid primary key,
              number integer not null constraint ux_freeze_number unique,
              label text not null constraint ck_freeze_label check (char_length(label) between 1 and 100),
              cutoff date not null,
              criteria jsonb not null,
              counts jsonb not null,
              open_queries integer not null,
              previous_id uuid references research.freeze (id),
              created_by uuid not null,
              created_at timestamptz not null);
            create unique index ux_freeze_label on research.freeze (lower(label));
            create table research.freeze_file (
              freeze_id uuid not null references research.freeze (id),
              name text not null,
              rows integer,
              bytes integer not null,
              sha256 text not null constraint ck_freeze_file_sha256 check (sha256 ~ '^[0-9a-f]{"{64}"}$'),
              content bytea not null,
              primary key (freeze_id, name));
            create table research.download (
              id uuid primary key,
              freeze_id uuid not null references research.freeze (id),
              file text not null,
              staff_id uuid not null,
              at timestamptz not null);
            create index ix_download_at on research.download (at desc);

            create function research.refuse_change() returns trigger language plpgsql as $f$
            begin
              raise exception '% is locked: make a new freeze instead', tg_table_name using errcode = 'restrict_violation';
            end
            $f$;
            create trigger locked before update or delete or truncate on research.freeze for each statement execute function research.refuse_change();
            create trigger locked before update or delete or truncate on research.freeze_file for each statement execute function research.refuse_change();
            create trigger locked before update or delete or truncate on research.download for each statement execute function research.refuse_change();

            revoke all on research.freeze, research.freeze_file, research.download from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};
            -- The refresh updates the planner's statistics of the copy it has just written.
            grant maintain on analytics.research_visit to {SiteIsolationMigrations.SystemRole};
            grant select, insert on research.freeze, research.freeze_file, research.download to {SiteIsolationMigrations.SystemRole};
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            revoke maintain on analytics.research_visit from {SiteIsolationMigrations.SystemRole};
            drop table research.download, research.freeze_file, research.freeze;
            drop function research.refuse_change;
            """);
    }
}
