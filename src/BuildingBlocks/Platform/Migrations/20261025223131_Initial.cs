using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;
using static TriageHub.BuildingBlocks.Persistence.SiteIsolationMigrations;

#nullable disable

namespace TriageHub.BuildingBlocks.Platform.Migrations
{
    /// <summary>
    /// The platform tables (review N6, S9; ADR 0015 S6). Grants are per table: the app role writes receipts and outbox rows
    /// and reads its site's feed; the system role runs the dispatcher and pruning.
    /// </summary>
    internal partial class Initial : Migration
    {
        private static readonly string[] SiteTables = ["command_receipt", "outbox", "feed_version", "change_feed"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "platform");
            migrationBuilder.Sql($"""
                grant usage on schema platform to {AppRole}, {SystemRole};

                -- One row per Idempotency-Key, written with the change it guards; kept 30 days.
                create table platform.command_receipt (
                  idempotency_key uuid primary key,
                  site_id uuid not null,
                  request_hash bytea not null,
                  command_type text not null,
                  device_id uuid,
                  staff_id uuid,
                  received_at timestamptz not null,
                  expires_at timestamptz not null,
                  response_status integer,
                  response_headers jsonb,
                  response_body bytea);
                create index ix_command_receipt_expires_at on platform.command_receipt (expires_at);

                -- Events written with the change that raised them; seq is the dispatch order.
                create table platform.outbox (
                  seq bigint generated always as identity primary key,
                  id uuid not null unique,
                  site_id uuid not null,
                  type text not null,
                  entity text not null,
                  entity_id text not null,
                  payload jsonb not null,
                  occurred_at timestamptz not null,
                  attempts integer not null default 0,
                  next_attempt_at timestamptz,
                  last_error text,
                  dispatched_at timestamptz,
                  dead_lettered_at timestamptz);
                create index ix_outbox_pending on platform.outbox (seq) where dispatched_at is null and dead_lettered_at is null;

                -- The last feed version per site; never pruned, so versions keep rising after old feed rows go.
                create table platform.feed_version (
                  site_id uuid primary key,
                  version bigint not null);

                -- What each site's clients catch up from (ADR 0010); kept 7 days.
                create table platform.change_feed (
                  site_id uuid not null,
                  version bigint not null,
                  outbox_id uuid not null unique,
                  type text not null,
                  entity text not null,
                  entity_id text not null,
                  change jsonb not null,
                  at timestamptz not null,
                  primary key (site_id, version));
                create index ix_change_feed_at on platform.change_feed (at);

                -- The single dispatcher's lease.
                create table platform.dispatcher_lease (
                  name text primary key,
                  holder uuid not null,
                  expires_at timestamptz not null);

                grant select, insert, update on platform.command_receipt to {AppRole};
                grant select, insert, update, delete on platform.command_receipt to {SystemRole};
                grant insert on platform.outbox to {AppRole};
                grant select, insert, update, delete on platform.outbox to {SystemRole};
                grant select on platform.change_feed to {AppRole};
                grant select, insert, delete on platform.change_feed to {SystemRole};
                grant select, insert, update on platform.feed_version, platform.dispatcher_lease to {SystemRole};
                """);

            foreach (var table in SiteTables)
            {
                migrationBuilder.EnableSiteIsolation("platform", table);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                drop table platform.dispatcher_lease, platform.change_feed, platform.feed_version, platform.outbox, platform.command_receipt;
                revoke usage on schema platform from {AppRole}, {SystemRole};
                """);
        }
    }
}
