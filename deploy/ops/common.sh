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
   and not (schemaname = 'audit' and tablename like 'chain\_%') -- rows move between these by themselves; check_audit covers them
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

# "t" when the database has the chain, "f" when it is older; fails when it cannot be asked.
has_audit_chain() { psql -qtA -v ON_ERROR_STOP=1 -c "select to_regclass('audit.chain_link') is not null"; }

# One line per audit chain, "chain<TAB>last link's number<TAB>its hash" (ADR 0038); nothing on a database older than the chain.
audit_heads() {
  local present
  present="$(has_audit_chain)" || return 1
  [[ "$present" == "t" ]] || return 0
  psql -qtAF $'\t' -v ON_ERROR_STOP=1 -c "select chain, seq, encode(link_hash, 'hex') from audit.chain_heads() order by chain"
}

# Checks the audit log against its chain (ADR 0038). "set -e" is off inside a function called with "||", so every query
# that fails is caught here: a check that did not run must never print ok.
check_audit() {
  local bad links
  bad="$(psql -qtAF ' ' -v ON_ERROR_STOP=1 -c "select problem, count(*), 'first: chain', min(chain::text), 'link', min(seq) from audit.chain_problems() group by problem order by problem")" \
    && links="$(psql -qtA -v ON_ERROR_STOP=1 -c "select count(*) from audit.chain_link")" \
    || { echo "FAIL  the audit check did not run" >&2; return 1; }
  if [[ -z "$bad" ]]; then echo "ok    audit log matches its chain ($links links)"; else echo "FAIL  audit log: $bad" >&2; return 1; fi
}

# Checks that the chain still holds the heads a backup's manifest recorded.
check_heads() { # check_heads <manifest>
  local heads lost
  heads="$(awk -F'\t' '$1 == "audit" { printf "%s(\x27%s\x27::uuid, %s::bigint, \x27%s\x27)", (n++ ? "," : ""), $2, $3, $4 }' "$1")"
  if [[ -z "$heads" ]]; then
    # An empty chain has no heads; anything else without them is an old or a damaged manifest.
    if grep -q '^audit-chain' "$1"; then echo "ok    the audit chain was empty at $(basename "$1")"; return 0; fi
    echo "NOT CHECKED  $(basename "$1") has no audit heads: it is older than the chain, or damaged" >&2
    return 0
  fi
  lost="$(psql -qtA -v ON_ERROR_STOP=1 -c "select count(*) from (values $heads) h (chain, seq, hash) where not exists (select 1 from audit.chain_link l where l.chain = h.chain and l.seq = h.seq and encode(l.link_hash, 'hex') = h.hash)")" \
    || { echo "FAIL  the audit heads were not checked" >&2; return 1; }
  if [[ "$lost" == "0" ]]; then echo "ok    audit chain contains the heads of $(basename "$1")"; else echo "FAIL  audit chain was rewritten or cut since $(basename "$1"): $lost heads are gone" >&2; return 1; fi
}

# "tables with a policy<TAB>of those, how many have row security forced": RLS must survive a restore (ADR 0006).
rls_state() {
  psql -qtAF $'\t' -v ON_ERROR_STOP=1 <<'SQL'
select count(*), count(*) filter (where c.relrowsecurity and c.relforcerowsecurity)
  from (select distinct schemaname, tablename from pg_policies) p
  join pg_class c on c.oid = format('%I.%I', p.schemaname, p.tablename)::regclass;
SQL
}
