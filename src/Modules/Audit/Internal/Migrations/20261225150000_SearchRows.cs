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
            -- One person over weeks, and one day over all hospitals. The second is small: the rows arrive in the order of time.
            create index ix_audit_log_actor_at on audit.audit_log (actor_id, at);
            create index ix_audit_log_at on audit.audit_log using brin (at);

            create function audit.search_rows(from_at timestamptz, to_at timestamptz, only_site uuid, actors uuid[], only_role text, action_pattern text, most integer)
            returns table (at timestamptz, site_id uuid, actor_id uuid, role text, action text, entity text, record_id uuid, fields text[], intact boolean)
            language sql stable security definer set search_path = pg_catalog
            as $$
              select a.at, a.site_id, a.actor_id, a.role, a.action, a.entity,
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
                       order by l.at desc, l.id desc limit most) a
               order by a.at desc, a.id desc
            $$;
            revoke all on function audit.search_rows(timestamptz, timestamptz, uuid, uuid[], text, text, integer) from public;
            grant execute on function audit.search_rows(timestamptz, timestamptz, uuid, uuid[], text, text, integer) to {AppRole};
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop function audit.search_rows(timestamptz, timestamptz, uuid, uuid[], text, text, integer);
            drop index audit.ix_audit_log_at;
            drop index audit.ix_audit_log_actor_at;
            """);
    }
}
