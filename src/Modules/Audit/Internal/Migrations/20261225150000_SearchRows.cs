using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static TriageHub.BuildingBlocks.Persistence.SiteIsolationMigrations;

#nullable disable

namespace TriageHub.Modules.Audit.Internal.Migrations
{
    /// <summary>
    /// Searching the log by time, hospital, person, role and kind of action (ADR 0046). As <c>audit.entity_rows</c>: it runs as the
    /// owner, checks the site itself, and returns who did what when and the names of the changed fields, never a value.
    /// </summary>
    [DbContext(typeof(AuditDbContext))]
    [Migration("20261225150000_SearchRows")]
    internal sealed class SearchRows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            -- One person over weeks, and all hospitals from the newest row. One hospital has its index already.
            create index ix_audit_log_actor_at on audit.audit_log (actor_id, at);
            create index ix_audit_log_at on audit.audit_log (at, id);

            create function audit.search_rows(from_at timestamptz, to_at timestamptz, only_site uuid, actors uuid[], only_role text, action_pattern text, before_at timestamptz, before_id uuid, most integer)
            returns table (id uuid, at timestamptz, device_id uuid, site_id uuid, actor_id uuid, role text, action text, entity text, record_id uuid, fields text[], intact boolean)
            language sql stable security definer set search_path = pg_catalog
            -- Each filter is optional, so a plan made for all values would read the whole period.
            set plan_cache_mode = force_custom_plan
            as $$
              select a.id, a.at, a.device_id, a.site_id, a.actor_id, a.role, a.action, a.entity,
                     -- Some rows keep what was asked for here, not the id of a record.
                     case when a.entity_id ~ '^[0-9a-f]{"{8}"}(-[0-9a-f]{"{4}"}){"{3}"}-[0-9a-f]{"{12}"}$' then a.entity_id::uuid end,
                     (select array_agg(k order by k) from jsonb_object_keys(case when a.action = 'update' and jsonb_typeof(a.after) = 'object' then a.after else jsonb_build_object() end) k),
                     a.row_hash = audit.row_hash(a.id, a.at, a.actor_id, a.role, a.site_id, a.device_id, a.action, a.entity, a.entity_id, a.before, a.after)
                from (select l.* from audit.audit_log l
                       where l.at >= from_at and l.at < to_at
                         and case current_setting('app.scope', true)
                               when 'site' then l.site_id = nullif(current_setting('app.site_id', true), '')::uuid
                               when 'all' then true
                               else false
                             end
                         and (only_site is null or l.site_id = only_site)
                         and (actors is null or l.actor_id = any(actors))
                         and (only_role is null or l.role = only_role)
                         and (action_pattern is null or l.action ~ action_pattern)
                         -- The next page goes on behind the last row of the one before.
                         and (before_at is null or (l.at, l.id) < (before_at, before_id))
                       order by l.at desc, l.id desc limit most) a
               order by a.at desc, a.id desc
            $$;
            revoke all on function audit.search_rows(timestamptz, timestamptz, uuid, uuid[], text, text, timestamptz, uuid, integer) from public;
            grant execute on function audit.search_rows(timestamptz, timestamptz, uuid, uuid[], text, text, timestamptz, uuid, integer) to {AppRole};
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop function audit.search_rows(timestamptz, timestamptz, uuid, uuid[], text, text, timestamptz, uuid, integer);
            drop index audit.ix_audit_log_at;
            drop index audit.ix_audit_log_actor_at;
            """);
    }
}
