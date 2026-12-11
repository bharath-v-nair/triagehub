# Shared by backup.sh and restore.sh (sourced, not run).
# Turns a postgresql://user:password@host[:port]/database?sslmode=... string into the libpq environment variables, so the
# password never appears on a command line (where `ps` shows it) and is never printed.
# Limits: the password is used as written, not percent-decoded (Neon's generated ones are plain letters and digits), and it
# must not contain '/' or '?'. Only sslmode is read from the options (channel_binding and the rest are ignored).
use_database_url() {
  local url="$1" rest creds hostpart hostport query
  [[ "$url" == postgres://* || "$url" == postgresql://* ]] || { echo "DATABASE_URL must start with postgresql://" >&2; return 1; }
  rest="${url#*://}"
  creds="${rest%@*}"
  hostpart="${rest##*@}"
  [[ "$rest" == *@* ]] || { echo "DATABASE_URL has no user@host part" >&2; return 1; }
  hostport="${hostpart%%/*}"
  PGDATABASE="${hostpart#*/}"; PGDATABASE="${PGDATABASE%%\?*}"
  PGUSER="${creds%%:*}"
  [[ "$creds" == *:* ]] && PGPASSWORD="${creds#*:}"
  PGHOST="${hostport%%:*}"
  PGPORT=5432; [[ "$hostport" == *:* ]] && PGPORT="${hostport##*:}"
  query=""; [[ "$hostpart" == *\?* ]] && query="${hostpart#*\?}"
  case "&$query&" in *"&sslmode="*) PGSSLMODE="${query#*sslmode=}"; PGSSLMODE="${PGSSLMODE%%&*}" ;; esac
  export PGHOST PGPORT PGDATABASE PGUSER PGSSLMODE
  [[ -n "${PGPASSWORD:-}" ]] && export PGPASSWORD
  return 0
}

# One line per table, "schema.table<TAB>rows", counted exactly. Needs a role that RLS does not filter (the admin role):
# with forced row-level security the owner role would count 0.
table_counts() {
  psql -qtAF $'\t' -v ON_ERROR_STOP=1 <<'SQL'
select schemaname || '.' || tablename,
       (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I.%I', schemaname, tablename), false, true, '')))[1]::text
  from pg_tables
 where schemaname not in ('pg_catalog', 'information_schema')
 order by 1;
SQL
}

# One line per module, "schema.table<TAB>latest migration id": the schema version the data belongs to.
migration_versions() {
  psql -qtAF $'\t' -v ON_ERROR_STOP=1 <<'SQL'
select schemaname || '.' || tablename,
       (xpath('/row/c/text()', query_to_xml(format('select max("MigrationId") as c from %I.%I', schemaname, tablename), false, true, '')))[1]::text
  from pg_tables
 where tablename = '__ef_migrations_history'
 order by 1;
SQL
}

# "tables with a policy<TAB>of those, how many have row security forced": RLS must survive a restore (ADR 0006).
rls_state() {
  psql -qtAF $'\t' -v ON_ERROR_STOP=1 <<'SQL'
select count(*), count(*) filter (where c.relrowsecurity and c.relforcerowsecurity)
  from (select distinct schemaname, tablename from pg_policies) p
  join pg_class c on c.oid = format('%I.%I', p.schemaname, p.tablename)::regclass;
SQL
}
