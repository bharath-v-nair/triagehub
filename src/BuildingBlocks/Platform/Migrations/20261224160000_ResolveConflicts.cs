using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static TriageHub.BuildingBlocks.Persistence.SiteIsolationMigrations;

#nullable disable

namespace TriageHub.BuildingBlocks.Platform.Migrations
{
    /// <summary>
    /// S19 (ADR 0037): the kind <c>zone_conflict</c>, how a conflict ended, and the right of the app role to end one of its own
    /// site. A trigger keeps the rest: what was in conflict never changes, and a resolved conflict stays resolved.
    /// </summary>
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261224160000_ResolveConflicts")]
    internal sealed class ResolveConflicts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql($"""
                alter table platform.sync_conflict
                  drop constraint sync_conflict_kind_check,
                  add constraint sync_conflict_kind_check check (kind in ('second_disposition', 'uhid_clash', 'stub_merge', 'zone_conflict')),
                  add column outcome text,
                  add column note text check (length(note) <= 300);
                create unique index ux_sync_conflict_open_zone on platform.sync_conflict (arrival_id) where kind = 'zone_conflict' and status = 'open';
                grant update (status, resolved_by, resolved_at, outcome, note, payload) on platform.sync_conflict to {AppRole};
                create function platform.keep_sync_conflict() returns trigger language plpgsql as $f$
                begin
                  if old.status = 'resolved' or new.status <> 'resolved'
                     or (new.id, new.site_id, new.arrival_id, new.kind, new.first_ref, new.second_ref, new.created_at)
                        is distinct from (old.id, old.site_id, old.arrival_id, old.kind, old.first_ref, old.second_ref, old.created_at)
                     or not new.payload @> old.payload then
                    raise exception 'a sync conflict is resolved once and otherwise never changed' using errcode = 'check_violation';
                  end if;
                  return new;
                end $f$;
                create trigger keep_sync_conflict before update on platform.sync_conflict for each row execute function platform.keep_sync_conflict();
                """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql($"""
                drop trigger keep_sync_conflict on platform.sync_conflict;
                drop function platform.keep_sync_conflict();
                revoke update (status, resolved_by, resolved_at, outcome, note, payload) on platform.sync_conflict from {AppRole};
                drop index platform.ux_sync_conflict_open_zone;
                delete from platform.sync_conflict where kind = 'zone_conflict';
                alter table platform.sync_conflict
                  drop column outcome, drop column note,
                  drop constraint sync_conflict_kind_check,
                  add constraint sync_conflict_kind_check check (kind in ('second_disposition', 'uhid_clash', 'stub_merge'));
                """);
    }
}
