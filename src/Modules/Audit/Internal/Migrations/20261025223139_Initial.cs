using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;
using static TriageHub.BuildingBlocks.Persistence.SiteIsolationMigrations;

#nullable disable

namespace TriageHub.Modules.Audit.Internal.Migrations
{
    /// <summary>
    /// <c>audit.audit_log</c> (ADR 0011, ADR 0015): insert only for the runtime roles, monthly partitions for the trial
    /// period plus a default partition, and a per-row SHA-256 set by trigger over the stored columns, so
    /// <c>audit.row_hash(...)</c> recomputed later shows any changed row. The Phase 3 chainer adds <c>prev_hash</c>.
    /// </summary>
    internal partial class Initial : Migration
    {
        private static readonly DateTime FirstMonth = new(2026, 10, 1);
        private static readonly DateTime EndMonth = new(2029, 1, 1);

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "audit");
            migrationBuilder.Sql($"""
                grant usage on schema audit to {AppRole}, {SystemRole};

                create table audit.audit_log (
                  id uuid not null,
                  at timestamptz not null,
                  actor_id uuid,
                  role text,
                  site_id uuid,
                  device_id uuid,
                  action text not null,
                  entity text not null,
                  entity_id text,
                  before jsonb,
                  after jsonb,
                  row_hash bytea not null,
                  prev_hash bytea, -- set by the Phase 3 chainer; not part of row_hash
                  primary key (id, at)
                ) partition by range (at);
                create index ix_audit_log_entity on audit.audit_log (entity, entity_id);
                create index ix_audit_log_site_at on audit.audit_log (site_id, at);

                -- Times enter the hash as microseconds since the epoch, so the session time zone cannot change it.
                create function audit.row_hash(
                  id uuid, at timestamptz, actor_id uuid, role text, site_id uuid, device_id uuid,
                  action text, entity text, entity_id text, before jsonb, after jsonb)
                returns bytea language sql immutable set search_path = pg_catalog
                as $$ select sha256(convert_to(jsonb_build_array(
                  $1, (extract(epoch from $2) * 1000000)::bigint, $3, $4, $5, $6, $7, $8, $9, $10, $11)::text, 'UTF8')) $$;

                create function audit.set_row_hash() returns trigger language plpgsql set search_path = pg_catalog
                as $$ begin
                  new.row_hash := audit.row_hash(new.id, new.at, new.actor_id, new.role, new.site_id, new.device_id,
                                                 new.action, new.entity, new.entity_id, new.before, new.after);
                  return new;
                end $$;
                create trigger set_row_hash before insert on audit.audit_log for each row execute function audit.set_row_hash();

                grant insert on audit.audit_log to {AppRole}, {SystemRole};
                create table audit.audit_log_default partition of audit.audit_log default;
                """);
            migrationBuilder.EnableAuditIsolation("audit", "audit_log");
            migrationBuilder.EnableAuditIsolation("audit", "audit_log_default");

            for (var month = FirstMonth; month < EndMonth; month = month.AddMonths(1))
            {
                var partition = $"audit_log_{month:yyyy_MM}";
                migrationBuilder.Sql($"""
                    create table audit.{partition} partition of audit.audit_log
                      for values from ('{month:yyyy-MM-dd} 00:00+00') to ('{month.AddMonths(1):yyyy-MM-dd} 00:00+00');
                    """);
                migrationBuilder.EnableAuditIsolation("audit", partition);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                drop table audit.audit_log;
                drop function audit.set_row_hash();
                drop function audit.row_hash(uuid, timestamptz, uuid, text, uuid, uuid, text, text, text, jsonb, jsonb);
                revoke usage on schema audit from {AppRole}, {SystemRole};
                """);
        }
    }
}
