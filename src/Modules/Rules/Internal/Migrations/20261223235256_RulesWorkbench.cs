using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Rules.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class RulesWorkbench : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "draft",
                schema: "rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    based_on = table.Column<Guid>(type: "uuid", nullable: false),
                    version_no = table.Column<int>(type: "integer", nullable: false),
                    definition = table.Column<string>(type: "jsonb", nullable: false),
                    reasons = table.Column<string>(type: "jsonb", nullable: false),
                    expected = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_name = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    return_note = table.Column<string>(type: "text", nullable: true),
                    signed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    signed_by_name = table.Column<string>(type: "text", nullable: true),
                    signed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    golden_cases = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_draft", x => x.id);
                    table.CheckConstraint("ck_draft_signed", "(status = 'published') = (signed_at is not null) and (signed_at is null) = (signed_by is null) and signed_by is distinct from author_id");
                    table.CheckConstraint("ck_draft_status", "status in ('editing', 'submitted', 'published', 'discarded')");
                    table.ForeignKey(
                        name: "FK_draft_rule_version_based_on",
                        column: x => x.based_on,
                        principalSchema: "rules",
                        principalTable: "rule_version",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_draft_based_on",
                schema: "rules",
                table: "draft",
                column: "based_on");

            // ADR 0035: one open draft; a closed one stays as it is. The app role writes the text of a draft, never who signed it.
            // A version is added only by publish_draft, which copies a submitted draft and takes a signer other than its author.
            migrationBuilder.Sql($"""
                create unique index ux_draft_open on rules.draft ((true)) where status in ('editing', 'submitted');
                revoke insert, update, delete on rules.draft from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};
                grant insert (id, based_on, version_no, definition, reasons, expected, status, author_id, author_name, created_at, revision, return_note,
                              signed_by, signed_by_name, signed_at, golden_cases) on rules.draft to {SiteIsolationMigrations.AppRole};
                grant update (definition, reasons, expected, status, return_note) on rules.draft to {SiteIsolationMigrations.AppRole};

                create function rules.keep_draft() returns trigger language plpgsql as $$
                begin
                  if tg_op = 'INSERT' then
                    if new.status <> 'editing' then
                      raise exception 'A rule draft starts open' using errcode = 'restrict_violation';
                    end if;
                  elsif old.status in ('published', 'discarded')
                     or (old.status = 'submitted' and (old.definition, old.reasons, old.expected) is distinct from (new.definition, new.reasons, new.expected)) then
                    raise exception 'A submitted or closed rule draft does not change' using errcode = 'restrict_violation';
                  end if;
                  if tg_op = 'UPDATE' then new.revision := old.revision + 1; end if;
                  return new;
                end $$;
                create trigger keep_draft before insert or update on rules.draft for each row execute function rules.keep_draft();

                create function rules.publish_draft(p_id uuid, p_signer uuid, p_signer_name text, p_at timestamptz, p_golden_cases integer)
                returns void language plpgsql security definer set search_path = pg_catalog as $$
                begin
                  update rules.draft set status = 'published', signed_by = p_signer, signed_by_name = p_signer_name, signed_at = p_at, golden_cases = p_golden_cases
                   where id = p_id and status = 'submitted' and author_id <> p_signer;
                  if not found then
                    raise exception 'Only a submitted draft is published, by a person who did not write it' using errcode = 'restrict_violation';
                  end if;
                  insert into rules.rule_version (id, rule_set, version_no, status, definition, retriage_minutes, published_at)
                  select id, definition->>'ruleSet', version_no, 'published', definition, definition->'retriageMinutes', p_at from rules.draft where id = p_id;
                end $$;
                revoke all on function rules.publish_draft(uuid, uuid, text, timestamptz, integer) from public;
                grant execute on function rules.publish_draft(uuid, uuid, text, timestamptz, integer) to {SiteIsolationMigrations.AppRole};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "draft",
                schema: "rules");
            migrationBuilder.Sql("drop function rules.publish_draft(uuid, uuid, text, timestamptz, integer); drop function rules.keep_draft();");
        }
    }
}
