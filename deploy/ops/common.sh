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
  psql -qtAF $'\t' -v ON_ERROR_STOP=1 -c "select distinct on (chain) chain, seq, encode(link_hash, 'hex') from audit.chain_link order by chain, seq desc"
}

# Checks the audit log against its chain (ADR 0038). The query and both hash formulas are written out here and use built-in
# functions only: someone with the owner role can replace audit.chain_problems() with one that finds nothing.
# They must give the same result as audit.chain_problems, audit.row_hash and audit.link_hash (AuditChainTests compares them).
# "set -e" is off inside a function called with "||", so a query that fails is caught here: a check that did not run must never print ok.
check_audit() {
  local bad links
  bad="$(psql -qtAF ' ' -v ON_ERROR_STOP=1 <<'SQL'
set search_path = pg_catalog;
with links as (
  select l.*, lag(l.seq, 1, 0::bigint) over w as before_seq, lag(l.link_hash, 1, sha256('')) over w as before_hash
    from audit.chain_link l window w as (partition by l.chain order by l.seq)
), checked as (
  select case
           when l.seq <> l.before_seq + 1 or l.prev_hash <> l.before_hash then 'link_missing'
           when l.link_hash <> sha256(l.prev_hash || int8send(l.seq) || l.row_hash) then 'link_changed'
           when a.id is null then 'row_removed'
           when a.row_hash <> l.row_hash
             or a.row_hash <> sha256(convert_to(jsonb_build_array(a.id, (extract(epoch from a.at) * 1000000)::bigint, a.actor_id, a.role, a.site_id,
                  a.device_id, a.action, a.entity, a.entity_id, a.before, a.after)::text, 'UTF8')) then 'row_changed'
         end as problem, l.chain, l.seq
    from links l left join audit.audit_log a on a.id = l.audit_id and a.at = l.audit_at
), problems as (
  select * from checked where problem is not null
  union all
  select 'row_removed', null, null from audit.chain_queue q
   where not exists (select 1 from audit.audit_log a where a.id = q.audit_id and a.at = q.audit_at)
  union all
  select 'row_unlinked', coalesce(a.site_id, '00000000-0000-0000-0000-000000000000'), null from audit.audit_log a
   where not exists (select 1 from audit.chain_link l where l.audit_id = a.id and l.audit_at = a.at)
     and not exists (select 1 from audit.chain_queue q where q.audit_id = a.id and q.audit_at = a.at)
)
select problem, count(*), 'first: chain', min(chain::text), 'link', min(seq) from problems group by problem order by problem;
SQL
)" && links="$(psql -qtA -v ON_ERROR_STOP=1 -c "select count(*) from audit.chain_link")" \
    || { echo "FAIL  the audit check did not run" >&2; return 1; }
  if [[ -z "$bad" ]]; then echo "ok    audit log matches its chain ($links links)"; else echo "FAIL  audit log: $bad" >&2; return 1; fi
}

# Checks that the chain still holds the heads a backup's manifest recorded. The manifest says how many there are, so a manifest
# that lost lines is not taken for an empty chain. Returns 1 when something is wrong and 3 when nothing could be compared.
check_heads() { # check_heads <manifest>
  local heads lost recorded found
  recorded="$(awk -F'\t' '$1 == "audit-chain" { print $2 }' "$1")"
  if [[ -z "$recorded" ]]; then
    echo "NOT CHECKED  $(basename "$1") has no audit heads: it is older than the chain, or damaged" >&2
    return 3
  fi
  found="$(awk -F'\t' '$1 == "audit" { n++ } END { print n + 0 }' "$1")"
  [[ "$found" == "$recorded" ]] || { echo "FAIL  $(basename "$1") is damaged: $found of $recorded audit heads" >&2; return 1; }
  [[ "$found" != "0" ]] || { echo "ok    the audit chain was empty at $(basename "$1")"; return 0; }
  heads="$(awk -F'\t' '$1 == "audit" { printf "%s(\x27%s\x27::uuid, %s::bigint, \x27%s\x27)", (n++ ? "," : ""), $2, $3, $4 }' "$1")"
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
