#!/usr/bin/env bash
# Restores a backup.sh dump into an EMPTY database and checks the result. Usage:  restore.sh <file.dump>
#   DATABASE_URL   postgresql://... of an ADMIN role on the target database (it must exist and hold no tables).
#                  The three TriageHub roles must already exist on that server (deploy/db/init/10-roles.sh, or
#                  deploy/hosted/roles.sql on Neon): a dump holds a database's contents, not the server's roles.
# Checks, each a hard failure: the target was empty; every table has the row count the manifest recorded; every module is
# at the migration version the manifest recorded; every table with a policy still has row-level security forced;
# the audit log matches its chain, and the chain holds the heads the manifest recorded (ADR 0038).
# Prints per-table counts and the seconds taken; never the URL.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source "$here/common.sh"

dump="${1:?usage: restore.sh <file.dump>}"
manifest="${dump%.dump}.manifest"
[[ -f "$dump" ]] || { echo "No such file: $dump" >&2; exit 2; }
[[ -f "$manifest" ]] || { echo "No manifest next to the dump ($manifest): cannot verify, refusing" >&2; exit 2; }
: "${DATABASE_URL:?DATABASE_URL is not set}"
use_database_url "$DATABASE_URL"

existing="$(psql -qtA -c "select count(*) from pg_tables where schemaname not in ('pg_catalog', 'information_schema')")"
[[ "$existing" == "0" ]] || { echo "Target database $PGDATABASE is not empty ($existing tables): refusing to restore over it" >&2; exit 3; }

start=$SECONDS
# One transaction: a failure leaves the target empty again, not half-restored.
# --no-comments: "comment on extension vector" needs the extension's owner, which a non-superuser admin is not.
pg_restore --no-password --exit-on-error --single-transaction --no-comments --dbname "$PGDATABASE" "$dump"
psql -qtA -c "analyze" > /dev/null
elapsed=$((SECONDS - start))

fail=0
check() { # check <label> <expected> <actual>
  if [[ "$2" == "$3" ]]; then echo "ok    $1"; else echo "FAIL  $1: expected '$2', got '$3'" >&2; fail=1; fi
}
want() { awk -F'\t' -v k="$1" '$1 == k' "$manifest" | cut -f2- | sort; }

check "row counts per table" "$(want rows)" "$(table_counts | sort)"
check "migration version per module" "$(want migration)" "$(migration_versions | sort)"
check "row-level security (tables with a policy, of them forced)" "$(want rls)" "$(rls_state)"
rls="$(rls_state)"
[[ "${rls%%$'\t'*}" -gt 0 ]] || { echo "FAIL  no table has a policy: RLS is missing" >&2; fail=1; }
if [[ "$(psql -qtA -c "select to_regclass('audit.chain_link') is not null")" == "t" ]]; then
  check_audit || fail=1
  check_heads "$manifest" || fail=1
fi
table_counts | awk -F'\t' '$2 > 0' | sed 's/^/rows  /' | head -n 40
echo "restore_seconds=$elapsed"
exit "$fail"
