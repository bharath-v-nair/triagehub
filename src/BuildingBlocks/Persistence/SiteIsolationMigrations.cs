using Microsoft.EntityFrameworkCore.Migrations;

namespace TriageHub.BuildingBlocks.Persistence;

/// <summary>
/// Migration steps every module uses, so every schema has the same grants and every site-scoped table the same policies
/// (ADR 0006, ADR 0015 S7). The roles come from <c>deploy/db/init</c>; migrations run as <see cref="OwnerRole"/>.
/// </summary>
public static class SiteIsolationMigrations
{
    public const string OwnerRole = "triagehub_owner";
    public const string AppRole = "triagehub_app";
    public const string SystemRole = "triagehub_system";

    // Fail closed: an unset, empty or unknown app.scope, or an empty app.site_id, matches no row.
    // 'system' counts only for the system role; 'all' (central roles) reads every site.
    private const string Readable = $"""
        case current_setting('app.scope', true)
          when 'site' then site_id = nullif(current_setting('app.site_id', true), '')::uuid
          when 'all' then true
          when 'system' then current_user = '{SystemRole}'
          else false
        end
        """;

    // As above, but the all-sites scope is read only (ADR 0006: cross-site access by central roles is read only).
    private const string Writable = $"""
        case current_setting('app.scope', true)
          when 'site' then site_id = nullif(current_setting('app.site_id', true), '')::uuid
          when 'system' then current_user = '{SystemRole}'
          else false
        end
        """;

    /// <summary>Lets the runtime roles use the schema and read and write the tables the owner creates in it.</summary>
    public static void GrantSchemaToRuntimeRoles(this MigrationBuilder migration, string schema) => migration.Sql($"""
        grant usage on schema {schema} to {AppRole}, {SystemRole};
        alter default privileges for role {OwnerRole} in schema {schema}
          grant select, insert, update, delete on tables to {AppRole}, {SystemRole};
        """);

    public static void RevokeSchemaFromRuntimeRoles(this MigrationBuilder migration, string schema) => migration.Sql($"""
        alter default privileges for role {OwnerRole} in schema {schema}
          revoke select, insert, update, delete on tables from {AppRole}, {SystemRole};
        revoke usage on schema {schema} from {AppRole}, {SystemRole};
        """);

    /// <summary>Forced row-level security with the read and write policies on a table with a <c>site_id</c> column.</summary>
    public static void EnableSiteIsolation(this MigrationBuilder migration, string schema, string table) => migration.Sql($"""
        alter table {schema}.{table} enable row level security;
        alter table {schema}.{table} force row level security;
        create policy site_read on {schema}.{table} for select to {AppRole}, {SystemRole}
          using ({Readable});
        create policy site_write on {schema}.{table} for all to {AppRole}, {SystemRole}
          using ({Writable}) with check ({Writable});
        """);

    /// <summary>
    /// Forced row-level security for the audit log (ADR 0015 S7): one insert policy. A site scope writes its own site's
    /// rows; the all-sites scope may write any site's row, because central roles' reads are audited too; the runtime
    /// roles get no read, update or delete grant, so there is no policy for those.
    /// </summary>
    public static void EnableAuditIsolation(this MigrationBuilder migration, string schema, string table) => migration.Sql($"""
        alter table {schema}.{table} enable row level security;
        alter table {schema}.{table} force row level security;
        create policy audit_insert on {schema}.{table} for insert to {AppRole}, {SystemRole}
          with check ({Readable});
        """);

    public static void DisableSiteIsolation(this MigrationBuilder migration, string schema, string table) => migration.Sql($"""
        drop policy site_write on {schema}.{table};
        drop policy site_read on {schema}.{table};
        alter table {schema}.{table} no force row level security;
        alter table {schema}.{table} disable row level security;
        """);
}
