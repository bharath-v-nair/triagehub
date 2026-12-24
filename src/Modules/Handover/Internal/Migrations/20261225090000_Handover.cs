using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Handover.Internal.Migrations
{
    /// <summary>
    /// The approved handovers and their open items (ADR 0044). Append-only: a sheet and an item are never changed, and the
    /// closing of an item is a row of its own. A draft is never stored.
    /// </summary>
    [DbContext(typeof(HandoverDbContext))]
    [Migration("20261225090000_Handover")]
    internal sealed class Handover : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("create schema if not exists handover;");
            migrationBuilder.GrantSchemaToRuntimeRoles("handover");
            migrationBuilder.Sql($"""
                create table handover.sheet (
                  id uuid primary key,
                  site_id uuid not null,
                  areas text[] not null check (cardinality(areas) > 0),
                  prepared_at timestamptz not null,
                  approved_at timestamptz not null,
                  approved_by uuid not null,
                  approver_name text not null,
                  -- The facts that the server read at approval, and the lines and notes that the approver kept.
                  content jsonb not null);
                create index ix_sheet_site on handover.sheet (site_id, approved_at desc);

                create table handover.open_item (
                  id uuid primary key,
                  site_id uuid not null,
                  sheet_id uuid not null references handover.sheet (id),
                  arrival_id uuid not null,
                  body text not null constraint ck_open_item_body check (length(body) between 1 and 200),
                  opened_at timestamptz not null);
                create index ix_open_item_site on handover.open_item (site_id, opened_at);

                create table handover.item_closed (
                  item_id uuid primary key references handover.open_item (id),
                  site_id uuid not null,
                  sheet_id uuid not null references handover.sheet (id),
                  closed_at timestamptz not null,
                  closed_by uuid not null);

                create function handover.refuse_change() returns trigger language plpgsql as $$
                  begin raise exception 'an approved handover is never changed or removed'; end $$;
                create trigger locked before update or delete or truncate on handover.sheet for each statement execute function handover.refuse_change();
                create trigger locked before update or delete or truncate on handover.open_item for each statement execute function handover.refuse_change();
                create trigger locked before update or delete or truncate on handover.item_closed for each statement execute function handover.refuse_change();

                revoke update, delete on handover.sheet, handover.open_item, handover.item_closed from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};
                """);
            migrationBuilder.EnableSiteIsolation("handover", "sheet");
            migrationBuilder.EnableSiteIsolation("handover", "open_item");
            migrationBuilder.EnableSiteIsolation("handover", "item_closed");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                drop table handover.item_closed, handover.open_item, handover.sheet;
                drop function handover.refuse_change();
                """);
            migrationBuilder.RevokeSchemaFromRuntimeRoles("handover");
        }
    }
}
