using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static TriageHub.BuildingBlocks.Persistence.SiteIsolationMigrations;

#nullable disable

namespace TriageHub.BuildingBlocks.Platform.Migrations
{
    /// <summary>
    /// Sync conflicts kept for review (ADR 0015 B7): a second disposition, a UHID clash, a stub that matched no arrival.
    /// The app role inserts and reads its site's rows; the system role also resolves a stub_merge when the arrival arrives
    /// (the outbox dispatcher); the resolution screen (S19, Phase 3) will add the user path.
    /// </summary>
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261026190000_SyncConflict")]
    internal sealed class SyncConflict : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                create table platform.sync_conflict (
                  id uuid primary key,
                  site_id uuid not null,
                  arrival_id uuid not null,
                  kind text not null check (kind in ('second_disposition', 'uhid_clash', 'stub_merge')),
                  first_ref text not null,
                  second_ref text not null,
                  payload jsonb not null,
                  status text not null check (status in ('open', 'resolved')),
                  created_at timestamptz not null,
                  resolved_by uuid,
                  resolved_at timestamptz);
                create index ix_sync_conflict_site_status on platform.sync_conflict (site_id, status);
                grant select, insert on platform.sync_conflict to {AppRole}, {SystemRole};
                grant update on platform.sync_conflict to {SystemRole};
                """);
            migrationBuilder.EnableSiteIsolation("platform", "sync_conflict");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableSiteIsolation("platform", "sync_conflict");
            migrationBuilder.Sql("drop table platform.sync_conflict;");
        }
    }
}
