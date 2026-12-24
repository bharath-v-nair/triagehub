using Microsoft.EntityFrameworkCore.Migrations;
using static TriageHub.BuildingBlocks.Persistence.SiteIsolationMigrations;

#nullable disable

namespace TriageHub.Modules.Audit.Internal.Migrations
{
    /// <summary>
    /// The hash chain over the audit log (ADR 0038), one chain per site (all zeros: rows without a site). A trigger puts every new
    /// row in a queue; <c>audit.link_rows</c> takes the queue in batches and appends links, so writers never wait for each other.
    /// The chain is its own table, so the log stays insert only. The functions run as the owner, the only role that may read the
    /// log here; the runtime roles may only run them.
    /// </summary>
    internal partial class HashChain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            alter table audit.audit_log drop column prev_hash;
            create policy audit_chain_read on audit.audit_log for select to {OwnerRole} using (true);

            create table audit.chain_link (
              chain uuid not null,
              seq bigint not null check (seq > 0),
              audit_id uuid not null,
              audit_at timestamptz not null,
              row_hash bytea not null,
              prev_hash bytea not null,
              link_hash bytea not null,
              primary key (chain, seq),
              unique (audit_id, audit_at)
            );
            create table audit.chain_queue (
              audit_id uuid not null,
              audit_at timestamptz not null,
              primary key (audit_at, audit_id)
            );
            create table audit.chain_check (
              id bigint generated always as identity primary key,
              at timestamptz not null,
              links bigint not null,
              problems integer not null,
              first_problem text,
              heads jsonb not null,
              closed_at timestamptz, -- a person closed the case (audit.close_case); an open one keeps the alarm on
              closed_note text
            );

            create function audit.queue_row() returns trigger language plpgsql security definer set search_path = pg_catalog
            as $$ begin
              insert into audit.chain_queue (audit_id, audit_at) values (new.id, new.at);
              return null;
            end $$;
            create trigger queue_row after insert on audit.audit_log for each row execute function audit.queue_row();
            insert into audit.chain_queue (audit_id, audit_at) select id, at from audit.audit_log;

            create function audit.link_hash(prev_hash bytea, seq bigint, row_hash bytea) returns bytea language sql immutable set search_path = pg_catalog
            as $$ select sha256($1 || int8send($2) || $3) $$;

            -- Appends up to $1 waiting rows to their chains; returns how many. One caller at a time: a second one returns 0.
            create function audit.link_rows(batch integer) returns integer language plpgsql security definer set search_path = pg_catalog
            as $$
            declare
              r record;
              head_chain uuid;
              head_seq bigint;
              head_hash bytea;
              done integer := 0;
            begin
              if not pg_try_advisory_xact_lock(hashtextextended('audit.chain', 0)) then
                return 0;
              end if;
              -- A deleted row that someone put back is queued again. Its old link still stands and the check compares the two;
              -- linking it twice would fail, and with it the linking of every site.
              delete from audit.chain_queue q using audit.chain_link l where l.audit_id = q.audit_id and l.audit_at = q.audit_at;
              for r in
                with waiting as (
                  select a.id, a.at, a.row_hash, coalesce(a.site_id, '00000000-0000-0000-0000-000000000000') as chain
                    from audit.chain_queue q join audit.audit_log a on a.id = q.audit_id and a.at = q.audit_at
                   order by q.audit_at, q.audit_id limit batch)
                select * from waiting order by chain, at, id
              loop
                if head_chain is distinct from r.chain then
                  head_chain := r.chain;
                  select l.seq, l.link_hash into head_seq, head_hash from audit.chain_link l where l.chain = r.chain order by l.seq desc limit 1;
                  if not found then
                    head_seq := 0;
                    head_hash := sha256('');
                  end if;
                end if;
                insert into audit.chain_link (chain, seq, audit_id, audit_at, row_hash, prev_hash, link_hash)
                values (r.chain, head_seq + 1, r.id, r.at, r.row_hash, head_hash, audit.link_hash(head_hash, head_seq + 1, r.row_hash))
                returning seq, link_hash into head_seq, head_hash;
                delete from audit.chain_queue where audit_at = r.at and audit_id = r.id;
                done := done + 1;
              end loop;
              return done;
            end $$;

            create function audit.chain_heads() returns table (chain uuid, seq bigint, link_hash bytea) language sql stable security definer set search_path = pg_catalog
            as $$ select distinct on (l.chain) l.chain, l.seq, l.link_hash from audit.chain_link l order by l.chain, l.seq desc $$;

            -- Everything that does not fit, in one statement, so rows linked meanwhile do not show as a problem.
            create function audit.chain_problems() returns table (problem text, chain uuid, seq bigint, audit_id uuid)
            language sql stable security definer set search_path = pg_catalog
            as $$
              with links as (
                select l.*, lag(l.seq, 1, 0::bigint) over w as before_seq, lag(l.link_hash, 1, sha256('')) over w as before_hash
                  from audit.chain_link l window w as (partition by l.chain order by l.seq)
              ), checked as (
                select case
                         when l.seq <> l.before_seq + 1 or l.prev_hash <> l.before_hash then 'link_missing'
                         when l.link_hash <> audit.link_hash(l.prev_hash, l.seq, l.row_hash) then 'link_changed'
                         when a.id is null then 'row_removed'
                         when a.row_hash <> l.row_hash
                           or a.row_hash <> audit.row_hash(a.id, a.at, a.actor_id, a.role, a.site_id, a.device_id, a.action, a.entity, a.entity_id, a.before, a.after)
                           then 'row_changed'
                       end as problem, l.chain, l.seq, l.audit_id
                  from links l left join audit.audit_log a on a.id = l.audit_id and a.at = l.audit_at
              )
              select * from checked where problem is not null
              union all
              select 'row_removed', null, null, q.audit_id from audit.chain_queue q
               where not exists (select 1 from audit.audit_log a where a.id = q.audit_id and a.at = q.audit_at)
              union all
              select 'row_unlinked', coalesce(a.site_id, '00000000-0000-0000-0000-000000000000'), null, a.id from audit.audit_log a
               where not exists (select 1 from audit.chain_link l where l.audit_id = a.id and l.audit_at = a.at)
                 and not exists (select 1 from audit.chain_queue q where q.audit_id = a.id and q.audit_at = a.at)
            $$;

            -- The nightly check: the problems, and whether the heads of the last good or closed check are still in the chain. A bad check
            -- never becomes the one to compare with. Returns the number found.
            create function audit.check_chains(checked_at timestamptz) returns integer language plpgsql security definer set search_path = pg_catalog
            as $$
            declare
              found_problems integer;
              first text;
              lost integer;
            begin
              -- No linking meanwhile, so the result and the heads belong together.
              perform pg_advisory_xact_lock(hashtextextended('audit.chain', 0));
              select count(*), min(problem) into found_problems, first from audit.chain_problems();
              select count(*) into lost
                from (select heads from audit.chain_check where problems = 0 or closed_at is not null order by id desc limit 1) c, jsonb_each(c.heads) h
               where not exists (select 1 from audit.chain_link l
                                  where l.chain = h.key::uuid and l.seq = (h.value->>'seq')::bigint and encode(l.link_hash, 'hex') = h.value->>'hash');
              insert into audit.chain_check (at, links, problems, first_problem, heads)
              select checked_at, (select count(*) from audit.chain_link), found_problems + lost, coalesce(first, case when lost > 0 then 'head_lost' end),
                     coalesce((select jsonb_object_agg(chain, jsonb_build_object('seq', seq, 'hash', encode(link_hash, 'hex'))) from audit.chain_heads()), jsonb_build_object());
              return found_problems + lost;
            end $$;

            -- Ends an alarm after a person has dealt with it (docs/runbook.md, section 7). For the owner role only, never the API.
            -- Closes the checks up to the one that was looked at, so a later finding that nobody has seen stays open.
            create function audit.close_case(up_to_check bigint, note text) returns integer language plpgsql security definer set search_path = pg_catalog
            as $$
            declare
              closed integer;
            begin
              if coalesce(btrim(note), '') = '' then
                raise exception 'write what was found and who decided';
              end if;
              update audit.chain_check set closed_at = now(), closed_note = note where problems > 0 and closed_at is null and id <= up_to_check;
              get diagnostics closed = row_count;
              return closed;
            end $$;

            revoke execute on function audit.close_case(bigint, text), audit.queue_row(), audit.link_rows(integer), audit.chain_heads(), audit.chain_problems(), audit.check_chains(timestamptz) from public;
            grant execute on function audit.link_rows(integer), audit.chain_heads(), audit.check_chains(timestamptz) to {SystemRole};
            grant select (id, at, problems, closed_at) on audit.chain_check to {AppRole};
            -- The admin role that takes the backups (deploy/ops) is not always a superuser.
            grant execute on function audit.chain_heads(), audit.chain_problems() to pg_read_all_data;
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            drop trigger queue_row on audit.audit_log;
            drop function audit.close_case(bigint, text);
            drop function audit.check_chains(timestamptz);
            drop function audit.chain_problems();
            drop function audit.chain_heads();
            drop function audit.link_rows(integer);
            drop function audit.link_hash(bytea, bigint, bytea);
            drop function audit.queue_row();
            drop table audit.chain_check, audit.chain_queue, audit.chain_link;
            drop policy audit_chain_read on audit.audit_log;
            alter table audit.audit_log add column prev_hash bytea;
            """);
    }
}
