#!/usr/bin/env bash
# Are the backups healthy? One line per problem and exit 1; otherwise one "ok" line. The container's health check, and for a person:
#   docker compose -f compose.yaml -f deploy/backup/compose.yaml exec backup /opt/backup/status.sh
set -uo pipefail
problems=0
bad() { echo "FAIL  $1" >&2; problems=1; }

hours="$(pgbackrest --stanza=triagehub info --output=json \
  | jq -r '[.[0].backup[]? | select(.error != true) | .timestamp.stop] | max | if . == null then "none" else ((now - .) / 3600 | floor) end')"
if [[ ! "$hours" =~ ^[0-9]+$ ]]; then bad "no backup can be read"; elif (( hours >= 26 )); then bad "the newest backup is $hours hours old"; fi

# Log files that wait to be sent: PostgreSQL keeps them, so the disk fills and the database stops if nobody looks.
waiting="$(psql -U postgres -d postgres -qtA -c "select count(*) from pg_ls_archive_statusdir() where name like '%.ready' and modification <= now() - interval '${WAIT_SECONDS:-300} seconds'")"
if [[ ! "$waiting" =~ ^[0-9]+$ ]]; then bad "the database did not answer"; elif (( waiting > 0 )); then bad "$waiting log files wait too long to be sent"; fi

(( problems == 0 )) && echo "ok    newest backup $hours hours old, no log file waiting"
exit "$problems"
