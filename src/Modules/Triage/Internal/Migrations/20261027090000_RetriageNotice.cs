using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>
    /// One row per arrival and due time the re-triage checker has announced (step 1.6b), so a due time is announced once,
    /// even with two instances. The system role writes it (the checker runs across sites); kept with the arrival's rows.
    /// </summary>
    [DbContext(typeof(TriageDbContext))]
    [Migration("20261027090000_RetriageNotice")]
    internal sealed class RetriageNotice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                create table triage.retriage_notice (
                  arrival_id uuid not null,
                  due_at timestamptz not null,
                  site_id uuid not null,
                  notified_at timestamptz not null,
                  primary key (arrival_id, due_at));
                grant select, insert on triage.retriage_notice to {SiteIsolationMigrations.SystemRole};
                revoke all on triage.retriage_notice from {SiteIsolationMigrations.AppRole};
                """);
            migrationBuilder.EnableSiteIsolation("triage", "retriage_notice");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("triage", "retriage_notice");
            migrationBuilder.Sql("drop table triage.retriage_notice;");
        }
    }
}
