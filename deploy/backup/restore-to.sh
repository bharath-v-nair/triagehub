#!/usr/bin/env bash
# Restores the database as it was at a chosen time into an EMPTY volume, and checks the copy. Runs inside the "restore" service.
#   restore-to.sh '2026-12-24 10:42:00+05:30'   the time must carry its offset, so that nobody restores 5½ hours beside it
#   restore-to.sh latest                        everything that was sent before the machine was lost
# Checks, each a hard failure: row-level security is forced on every table with a policy, and the audit log matches its chain.
# The copy sends no log files while it is checked, but it queues them (archive_command=false): the first one names the new history
# that starts here. Without it a later restore would follow the old history, back to the mistake. How to go live with it: docs/runbook.md section 4C.
set -euo pipefail
source /opt/ops/common.sh
target="${1:?usage: restore-to.sh <time with offset, or latest>}"
data=/var/lib/postgresql/18/docker
if [[ "$target" == latest ]]; then
  how=(--type=default)
elif [[ "$target" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}\ [0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?[+-][0-9]{2}(:[0-9]{2})?$ ]]; then
  how=(--type=time "--target=$target" --target-action=promote)
else
  echo "The time must look like '2026-12-24 10:42:00+05:30' (with the offset)" >&2; exit 2
fi
[[ ! -e "$data" || -z "$(ls -A "$data")" ]] || { echo "The volume is not empty: refusing to restore over it" >&2; exit 3; }
mkdir -p "$data" && chmod 700 "$data"

stopped() { # the server gave up, during the start or later
  tail -20 /tmp/restore.log >&2
  if grep -q "before configured recovery target was reached" /tmp/restore.log; then echo "FAIL  the log files do not reach that time" >&2; else echo "FAIL  the copy did not start" >&2; fi
  exit 1
}

start=$SECONDS
pgbackrest --stanza=triagehub "${how[@]}" restore
# Replays the log files up to the target, and only then accepts writes. If it never reaches the target, the server stops by itself.
pg_ctl -D "$data" -w -t 3600 -l /tmp/restore.log -o "-c archive_mode=on -c archive_command=/bin/false -c listen_addresses=''" start > /dev/null || { stopped; }
export PGUSER=postgres PGDATABASE=triagehub PGHOST=/var/run/postgresql
for _ in $(seq 3600); do [[ "$(psql -qtA -c 'select pg_is_in_recovery()')" == f ]] && break
  pg_ctl -D "$data" status > /dev/null || { stopped; }
  sleep 1
done
[[ "$(psql -qtA -c 'select pg_is_in_recovery()')" == f ]] || { echo "FAIL  the copy is still replaying after an hour" >&2; exit 1; }
elapsed=$((SECONDS - start))

fail=0
rls="$(rls_state)"
if [[ "${rls%%$'\t'*}" -gt 0 && "${rls%%$'\t'*}" == "${rls##*$'\t'}" ]]; then echo "ok    row-level security forced on ${rls%%$'\t'*} tables"; else echo "FAIL  row-level security (tables with a policy, of them forced): $rls" >&2; fail=1; fi
check_audit || fail=1
grep -oE "last completed transaction was at log time .*" /tmp/restore.log | tail -1 || true
pg_ctl -D "$data" -w -m fast stop > /dev/null
echo "restore_seconds=$elapsed"
exit "$fail"
