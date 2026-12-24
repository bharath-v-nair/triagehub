-- The four TriageHub roles on the hosted database (same as deploy/db/init/10-roles.sh, ADR 0006): made with SQL by the
-- database's admin role, never in the Neon console, so none gets BYPASSRLS. Safe to re-run: it creates what is missing and
-- sets each password to the value Render generated, so they always match. start.sh runs it with psql on every start.
-- The analyst's password is optional: without it the role exists (the migrations grant to it) but nobody can sign in as it.
\set ON_ERROR_STOP on
\getenv owner_password TRIAGEHUB_OWNER_PASSWORD
\getenv app_password TRIAGEHUB_APP_PASSWORD
\getenv system_password TRIAGEHUB_SYSTEM_PASSWORD
\getenv analyst_password TRIAGEHUB_ANALYST_PASSWORD

select format('create role %I login nosuperuser nocreatedb nocreaterole noinherit nobypassrls', r)
  from unnest(array['triagehub_owner', 'triagehub_app', 'triagehub_system', 'triagehub_analyst']) as r
 where not exists (select 1 from pg_roles where rolname = r)
\gexec

alter role triagehub_owner password :'owner_password';
alter role triagehub_app password :'app_password';
alter role triagehub_system password :'system_password';
\if :{?analyst_password}
alter role triagehub_analyst password :'analyst_password';
\else
alter role triagehub_analyst password null;
\endif

alter role triagehub_app set idle_in_transaction_session_timeout = '30s';
alter role triagehub_app set statement_timeout = '30s';
alter role triagehub_system set idle_in_transaction_session_timeout = '5min';
alter role triagehub_analyst set statement_timeout = '5s';
alter role triagehub_analyst set idle_in_transaction_session_timeout = '30s';
alter role triagehub_analyst set default_transaction_read_only = on;

revoke all on database :"db" from public;
grant connect, create on database :"db" to triagehub_owner;
grant connect on database :"db" to triagehub_app, triagehub_system, triagehub_analyst;
revoke create on schema public from public;

-- The protocol assistant's vectors (ADR 0031). Not a trusted extension, so the admin role creates it, not the owner.
create extension if not exists vector;

-- Which commit last migrated and seeded this database, so a woken container skips that work (0.1 CPU: minutes saved).
create table if not exists public.hosted_deploy (commit_sha text primary key, deployed_at timestamptz not null default now());
