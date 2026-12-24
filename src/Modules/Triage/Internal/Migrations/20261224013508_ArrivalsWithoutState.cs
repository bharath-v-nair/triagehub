using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Triage.Internal.Migrations
{
    /// <summary>
    /// <c>triage.arrival_without_state</c>: the arrivals nobody has triaged, called or seen yet, kept by triggers in the writer's own
    /// transaction. The board reads these and the open states by index; before, finding them meant reading a hospital's whole
    /// history on every board load (docs/nfr.md, N6). "Open unless the state says closed" stays the rule.
    /// </summary>
    internal partial class ArrivalsWithoutState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The owner is filtered by forced row security too, so it is lifted for the copy, inside this transaction.
            migrationBuilder.Sql("""
                -- Both tables at once and with a limit: a save in progress is waited for, and a long one fails the deploy, not the save.
                set local lock_timeout = '10s';
                lock table registration.arrival, triage.arrival_state in access exclusive mode;

                create table triage.arrival_without_state (
                  arrival_id uuid primary key,
                  site_id uuid not null
                );
                create index ix_arrival_without_state_site on triage.arrival_without_state (site_id);

                create function triage.arrival_registered() returns trigger language plpgsql set search_path = pg_catalog
                as $$ begin
                  insert into triage.arrival_without_state (arrival_id, site_id)
                  select n.id, n.site_id from added n where not exists (select 1 from triage.arrival_state s where s.arrival_id = n.id and s.site_id = n.site_id)
                  on conflict do nothing;
                  return null;
                end $$;
                create trigger arrival_registered after insert on registration.arrival
                  referencing new table as added for each statement execute function triage.arrival_registered();

                create function triage.arrival_state_made() returns trigger language plpgsql set search_path = pg_catalog
                as $$ begin
                  delete from triage.arrival_without_state w using added n where w.arrival_id = n.arrival_id and w.site_id = n.site_id;
                  return null;
                end $$;
                create trigger arrival_state_made after insert on triage.arrival_state
                  referencing new table as added for each statement execute function triage.arrival_state_made();

                -- Nothing deletes a state today. If something ever does, the patient goes back on the board, not off it.
                create function triage.arrival_state_gone() returns trigger language plpgsql set search_path = pg_catalog
                as $$ begin
                  insert into triage.arrival_without_state (arrival_id, site_id)
                  select a.id, a.site_id from gone g join registration.arrival a on a.id = g.arrival_id
                  on conflict do nothing;
                  return null;
                end $$;
                create trigger arrival_state_gone after delete on triage.arrival_state
                  referencing old table as gone for each statement execute function triage.arrival_state_gone();

                alter table registration.arrival no force row level security;
                alter table triage.arrival_state no force row level security;
                insert into triage.arrival_without_state (arrival_id, site_id)
                select a.id, a.site_id from registration.arrival a where not exists (select 1 from triage.arrival_state s where s.arrival_id = a.id and s.site_id = a.site_id);
                alter table registration.arrival force row level security;
                alter table triage.arrival_state force row level security;
                """);
            migrationBuilder.EnableSiteIsolation("triage", "arrival_without_state");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop trigger arrival_registered on registration.arrival;
            drop trigger arrival_state_made on triage.arrival_state;
            drop trigger arrival_state_gone on triage.arrival_state;
            drop function triage.arrival_state_gone();
            drop function triage.arrival_registered();
            drop function triage.arrival_state_made();
            drop table triage.arrival_without_state;
            """);
    }
}
