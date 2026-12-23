#!/usr/bin/env bash
# Creates the four TriageHub roles (ADR 0006, ADR 0015 S7). Run once per server as an administrator:
# the postgres image runs it on first start (docker-entrypoint-initdb.d); elsewhere run it by hand with the same
# variables. Roles are made with SQL, never a hosting console, so none gets BYPASSRLS (ADR 0006, Neon note).
#   triagehub_owner   owns the schemas and tables; runs the migration bundles; filtered by forced RLS like anyone else
#   triagehub_app     the API's live connection; sees one site's rows (or all sites read only) per transaction
#   triagehub_system  pre-scope lookups and background jobs; sees every site only inside its own 'system' scope
#   triagehub_analyst the data assistant (ADR 0032): reads the de-identified analytics views of one site, nothing else
set -euo pipefail

: "${POSTGRES_DB:?}" "${TRIAGEHUB_OWNER_PASSWORD:?}" "${TRIAGEHUB_APP_PASSWORD:?}" "${TRIAGEHUB_SYSTEM_PASSWORD:?}" "${TRIAGEHUB_ANALYST_PASSWORD:?}"

psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "$POSTGRES_DB" \
  -v db="$POSTGRES_DB" \
  -v owner_password="$TRIAGEHUB_OWNER_PASSWORD" \
  -v app_password="$TRIAGEHUB_APP_PASSWORD" \
  -v system_password="$TRIAGEHUB_SYSTEM_PASSWORD" \
  -v analyst_password="$TRIAGEHUB_ANALYST_PASSWORD" <<'SQL'
create role triagehub_owner login password :'owner_password' nosuperuser nocreatedb nocreaterole noinherit nobypassrls;
create role triagehub_app login password :'app_password' nosuperuser nocreatedb nocreaterole noinherit nobypassrls;
create role triagehub_system login password :'system_password' nosuperuser nocreatedb nocreaterole noinherit nobypassrls;
create role triagehub_analyst login password :'analyst_password' nosuperuser nocreatedb nocreaterole noinherit nobypassrls;

-- A request or job left open (a stuck client, a bug) gives its pooled connection back instead of holding it.
alter role triagehub_app set idle_in_transaction_session_timeout = '30s';
alter role triagehub_app set statement_timeout = '30s';
alter role triagehub_system set idle_in_transaction_session_timeout = '5min';
-- The data assistant's queries are short reads; the runner also sets the limit per transaction (ADR 0032).
alter role triagehub_analyst set statement_timeout = '5s';
alter role triagehub_analyst set idle_in_transaction_session_timeout = '30s';
alter role triagehub_analyst set default_transaction_read_only = on;

revoke all on database :"db" from public;
grant connect, create on database :"db" to triagehub_owner;
grant connect on database :"db" to triagehub_app, triagehub_system, triagehub_analyst;
revoke create on schema public from public;
SQL
