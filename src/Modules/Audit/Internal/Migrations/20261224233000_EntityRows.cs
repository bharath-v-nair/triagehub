using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static TriageHub.BuildingBlocks.Persistence.SiteIsolationMigrations;

#nullable disable

namespace TriageHub.Modules.Audit.Internal.Migrations
{
    /// <summary>
    /// Reading the log for one patient's timeline (ADR 0042). The runtime roles still cannot read the log. They can ask this function
    /// for the rows of named records: who did what when, and which fields changed, never the values. It runs as the owner, so it checks
    /// the site itself, by the same rule as the site policies.
    /// </summary>
    [DbContext(typeof(AuditDbContext))]
    [Migration("20261224233000_EntityRows")]
    internal sealed class EntityRows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            create function audit.entity_rows(entities text[], ids text[], most integer)
            returns table (at timestamptz, actor_id uuid, role text, action text, entity text, fields text[], intact boolean)
            language sql stable security definer set search_path = pg_catalog
            as $$
              select a.at, a.actor_id, a.role, a.action, a.entity,
                     (select array_agg(k order by k) from jsonb_object_keys(case when a.action = 'update' and jsonb_typeof(a.after) = 'object' then a.after else jsonb_build_object() end) k),
                     a.row_hash = audit.row_hash(a.id, a.at, a.actor_id, a.role, a.site_id, a.device_id, a.action, a.entity, a.entity_id, a.before, a.after)
                from unnest(entities, ids) as asked(entity, entity_id)
                join audit.audit_log a on a.entity = asked.entity and a.entity_id = asked.entity_id
               where case current_setting('app.scope', true)
                       when 'site' then a.site_id = nullif(current_setting('app.site_id', true), '')::uuid
                       when 'all' then true
                       else false
                     end
               order by a.at desc, a.id desc limit most
            $$;
            revoke all on function audit.entity_rows(text[], text[], integer) from public;
            grant execute on function audit.entity_rows(text[], text[], integer) to {AppRole};
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("drop function audit.entity_rows(text[], text[], integer);");
    }
}
