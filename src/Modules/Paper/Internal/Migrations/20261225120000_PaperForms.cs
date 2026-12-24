using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Paper.Internal.Migrations
{
    /// <summary>
    /// The paper forms and their entries (ADR 0045). Append-only: a second entry and a settled one are rows of their own, and
    /// <c>paper.current_form</c> says which one counts.
    /// </summary>
    [DbContext(typeof(PaperDbContext))]
    [Migration("20261225120000_PaperForms")]
    internal sealed class PaperForms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("create schema if not exists paper;");
            migrationBuilder.GrantSchemaToRuntimeRoles("paper");
            migrationBuilder.Sql($"""
                create table paper.form (
                  id uuid primary key,
                  site_id uuid not null,
                  -- The number written on the paper: the way back to it.
                  form_no text not null constraint ck_form_no check (form_no ~ '^[A-Z0-9][A-Z0-9/-]*$' and length(form_no) <= 20),
                  second_entry_due boolean not null,
                  created_at timestamptz not null,
                  constraint ux_form_no unique (site_id, form_no),
                  unique (id, site_id));

                create table paper.entry (
                  form_id uuid not null,
                  kind text not null constraint ck_entry_kind check (kind in ('first', 'second', 'settled')),
                  site_id uuid not null,
                  day date not null,
                  -- What the paper says, blank fields left out. No name, phone or free text.
                  content jsonb not null,
                  content_hash text not null,
                  rule_zone text constraint ck_entry_rule_zone check (rule_zone in ('red', 'yellow', 'green', 'incomplete')),
                  rule_version_id uuid,
                  -- What the rules needed and the paper did not say.
                  rule_missing text[] not null default array[]::text[],
                  -- The fields in which the second entry differs from the first.
                  differs text[] not null default array[]::text[],
                  reason text constraint ck_entry_reason check ((kind = 'settled') = (reason is not null)
                    and reason in ('typing_error', 'misread', 'unclear_writing', 'left_out')),
                  entered_by uuid not null,
                  entered_by_name text not null,
                  entered_at timestamptz not null,
                  primary key (form_id, kind),
                  foreign key (form_id, site_id) references paper.form (id, site_id));
                create index ix_entry_content on paper.entry (site_id, content_hash);

                create function paper.refuse_change() returns trigger language plpgsql as $$
                  begin raise exception 'a keyed-in paper form is never changed or removed'; end $$;
                create trigger locked before update or delete or truncate on paper.form for each statement execute function paper.refuse_change();
                create trigger locked before update or delete or truncate on paper.entry for each statement execute function paper.refuse_change();
                revoke update, delete on paper.form, paper.entry from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};

                -- The settled entry counts, else the first. The reader's own row-level security applies.
                create view paper.current_form with (security_invoker = true) as
                  select f.id, f.site_id, f.form_no, f.created_at, e.day, e.content, e.rule_zone, e.rule_version_id, e.rule_missing,
                         case when g.kind is not null then 'settled'
                              when s.kind is null then case when f.second_entry_due then 'waiting' else 'entered' end
                              when cardinality(s.differs) > 0 then 'differs'
                              else 'matched' end as status,
                         a.entered_by, a.entered_by_name, a.entered_at
                    from paper.form f
                    join paper.entry a on a.form_id = f.id and a.kind = 'first'
                    left join paper.entry s on s.form_id = f.id and s.kind = 'second'
                    left join paper.entry g on g.form_id = f.id and g.kind = 'settled'
                    join paper.entry e on e.form_id = f.id and e.kind = case when g.kind is null then 'first' else 'settled' end;
                revoke insert, update, delete on paper.current_form from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};
                """);
            migrationBuilder.EnableSiteIsolation("paper", "form");
            migrationBuilder.EnableSiteIsolation("paper", "entry");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                drop view paper.current_form;
                drop table paper.entry, paper.form;
                drop function paper.refuse_change();
                """);
            migrationBuilder.RevokeSchemaFromRuntimeRoles("paper");
        }
    }
}
