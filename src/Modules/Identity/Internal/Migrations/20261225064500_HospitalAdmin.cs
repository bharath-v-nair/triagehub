using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Identity.Internal.Migrations
{
    /// <summary>
    /// What a change in the scope of one hospital may not do (ADR 0049). The site policies hide other hospitals' roles and devices already;
    /// a person has no hospital of their own, so their open roles decide.
    /// </summary>
    internal partial class HospitalAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            -- In a hospital's scope the other hospitals' roles are hidden, so this one question is answered with the owner's eyes.
            create policy owner_read on identity.staff_role for select to {SiteIsolationMigrations.OwnerRole} using (true);
            create function identity.only_at(person uuid, site uuid) returns boolean
              language sql stable security definer set search_path = '' as $$
              select not exists (
                select 1 from identity.staff_role r
                 where r.staff_id = person and (r.valid_to is null or r.valid_to > now())
                   and (r.site_id is distinct from site or r.role = 'Admin'))
              $$;
            revoke all on function identity.only_at(uuid, uuid) from public;
            grant execute on function identity.only_at(uuid, uuid) to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};

            create policy hospital_gives on identity.staff_role as restrictive for insert to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}
              with check (current_setting('app.scope', true) = 'system' or (role in ('DEO', 'Nurse', 'Doctor', 'HospitalManager') and identity.only_at(staff_id, site_id)));
            create policy hospital_ends on identity.staff_role as restrictive for update to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}
              using (current_setting('app.scope', true) = 'system' or (role <> 'Admin' and identity.only_at(staff_id, site_id)))
              with check (current_setting('app.scope', true) = 'system' or (role in ('DEO', 'Nurse', 'Doctor', 'HospitalManager') and identity.only_at(staff_id, site_id)));
            create policy hospital_deletes_none on identity.staff_role as restrictive for delete to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}
              using (current_setting('app.scope', true) = 'system');

            create function identity.guard_staff() returns trigger language plpgsql set search_path = '' as $$
              declare site uuid := nullif(current_setting('app.site_id', true), '')::uuid;
              begin
                if current_setting('app.scope', true) = 'site' and (tg_op = 'DELETE' or not identity.only_at(old.id, site)
                    or not exists (select 1 from identity.staff_role r where r.staff_id = old.id and r.site_id = site and (r.valid_to is null or r.valid_to > now()))) then
                  raise exception 'a hospital changes only its own people' using errcode = '42501';
                end if;
                return case tg_op when 'DELETE' then old else new end;
              end $$;
            create trigger guard_staff before update or delete on identity.staff for each row execute function identity.guard_staff();

            -- A TV that waits for its code has no hospital yet: an admin of a hospital may find it and take it for that hospital only.
            create policy waiting_screen on identity.device_enrolment for select to {SiteIsolationMigrations.SystemRole}
              using (current_setting('app.scope', true) = 'site' and site_id is null and secret_hash is not null);
            create policy waiting_screen_taken on identity.device_enrolment for update to {SiteIsolationMigrations.SystemRole}
              using (current_setting('app.scope', true) = 'site' and site_id is null and secret_hash is not null)
              with check (site_id = nullif(current_setting('app.site_id', true), '')::uuid);
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop policy waiting_screen_taken on identity.device_enrolment;
            drop policy waiting_screen on identity.device_enrolment;
            drop trigger guard_staff on identity.staff;
            drop function identity.guard_staff();
            drop policy hospital_deletes_none on identity.staff_role;
            drop policy hospital_ends on identity.staff_role;
            drop policy hospital_gives on identity.staff_role;
            drop function identity.only_at(uuid, uuid);
            drop policy owner_read on identity.staff_role;
            """);
    }
}
