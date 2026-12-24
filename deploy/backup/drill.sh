#!/usr/bin/env bash
# The drill for backups to any minute (N17, ADR 0047), on a stack of its own (project triagehub-drill, demo data only):
#   1. writes a mark every second, deletes data "by mistake", goes on writing;
#   2. kills the database without warning and deletes its volume (the machine is lost);
#   3. restores to the second before the mistake, then to the newest state, and measures what is missing and how long it took;
#   4. goes live with the restored volume and checks that log files are sent again.
# Runs in CI on every build. DRILL_SCALE=30 adds about 450 MB, for a time that means something.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
export COMPOSE_PROJECT_NAME=triagehub-drill POSTGRES_PORT=55432 BACKUP_PASSPHRASE=drill-only POSTGRES_VOLUME=triagehub-drill-live
at_volume=triagehub-drill-at; newest_volume=triagehub-drill-newest; log="$(mktemp)"
dc() { docker compose -f compose.yaml -f deploy/backup/compose.yaml "$@"; }
sql() { dc exec -T postgres psql -U postgres -d triagehub -v ON_ERROR_STOP=1 -qtA -c "$1"; }
fail() { echo "FAIL: $*" >&2; dc logs --no-color --tail 30 postgres backup >&2 || true; exit 1; }
cleanup() { dc --profile restore down -v --remove-orphans > /dev/null 2>&1 || true; docker volume rm -f "$POSTGRES_VOLUME" $at_volume $newest_volume triagehub-drill-other triagehub-drill-future triagehub-drill-again > /dev/null 2>&1 || true; rm -f "$log"; }
trap cleanup EXIT
cleanup; log="$(mktemp)"

restore() { # restore <volume> <target>; prints the output
  RESTORE_VOLUME="$1" dc --progress quiet run --rm -T restore "$2"
}
copy() { # copy <volume> <sql>: asks a restored copy, without starting the stack on it
  docker run --rm -v "$1:/var/lib/postgresql" --user postgres --entrypoint bash triagehub-postgres:pg18 -c '
    d=/var/lib/postgresql/18/docker; pg_ctl -D $d -w -o "-c archive_mode=on -c archive_command=/bin/false -c listen_addresses=" start > /dev/null
    psql -d triagehub -qtA -c "$0"; pg_ctl -D $d -w -m fast stop > /dev/null' "$2"
}

echo "== Start, migrate, seed"
dc up -d --build seed > /dev/null 2>&1 || fail "the stack did not start"
[[ "$(docker wait "$(dc ps -aq seed)")" == 0 ]] || fail "the seed failed"
sql "create table public.drill_mark (at timestamptz primary key default clock_timestamp())"
[[ "${DRILL_SCALE:-0}" == 0 ]] || dc exec -T postgres pgbench -U postgres -i -q -s "$DRILL_SCALE" triagehub > /dev/null 2>&1
size="$(sql "select pg_size_pretty(pg_database_size('triagehub'))")"
# One linked audit row, so that the check of the audit chain has something to check.
sql "insert into audit.audit_log (id, at, action, entity) values (gen_random_uuid(), now(), 'drill', 'drill')"
dc exec -T postgres psql -U triagehub_system -d triagehub -v ON_ERROR_STOP=1 -qtA -c "select audit.link_rows(1000000)" > /dev/null
t=$SECONDS
dc up -d --wait --wait-timeout 600 backup > /dev/null 2>&1 || fail "no healthy backup"
echo "ok  first full backup of $size, service healthy after $((SECONDS - t)) s"

if dc exec -T -e PGBACKREST_REPO1_CIPHER_PASS=wrong backup /opt/backup/status.sh > "$log" 2>&1; then fail "the health check is green without a readable backup"; fi
grep -q "no backup can be read" "$log" || fail "the health check gave another reason: $(tail -3 "$log")"
echo "ok  the health check turns red when no backup can be read"

echo "== Marks, a mistake, more marks, then the machine is gone"
devices="$(sql "select count(*) from identity.device")"
[[ "$devices" -gt 0 ]] || fail "no seeded devices to lose"
sql "do \$\$ begin for i in 1..5 loop insert into public.drill_mark default values; commit; perform pg_sleep(1); end loop; end \$\$"
before="$(sql "select clock_timestamp()")"
sql "select pg_sleep(1); set session_replication_role = replica; delete from identity.device" > /dev/null
[[ "$(sql "select count(*) from identity.device")" == 0 ]] || fail "the mistake did not happen"
marks_before="$(sql "select count(*) from public.drill_mark where at < '$before'")"
sql "do \$\$ begin for i in 1..90 loop insert into public.drill_mark default values; commit; perform pg_sleep(1); end loop; end \$\$"
last="$(sql "select max(at) from public.drill_mark")"
dc kill postgres backup > /dev/null 2>&1; dc rm -fsv postgres backup seed migrate extensions > /dev/null 2>&1
docker volume rm "$POSTGRES_VOLUME" > /dev/null || fail "the live volume could not be deleted"
echo "ok  live volume deleted, last mark $last"

echo "== Restore to $before"
restore $at_volume "$before" > "$log" 2>&1 || { cat "$log" >&2; fail "restore to a time"; }
cat "$log"; grep -qE "audit log matches its chain \([1-9]" "$log" || fail "the restored audit chain is empty"
at_seconds="$(sed -n 's/^restore_seconds=//p' "$log")"
got="$(copy $at_volume "select (select count(*) from identity.device), (select count(*) from public.drill_mark), (select count(*) from public.drill_mark where at >= '$before')")"
[[ "$got" == "$devices|$marks_before|0" ]] || fail "the copy has '$got' (devices, marks, marks after the time), expected '$devices|$marks_before|0'"
echo "ok  all $devices devices are back, every mark before the time is there and none after it"

echo "== Restore everything that was sent"
restore $newest_volume latest > "$log" 2>&1 || { cat "$log" >&2; fail "restore to the newest state"; }
cat "$log"; newest_seconds="$(sed -n 's/^restore_seconds=//p' "$log")"
lost="$(copy $newest_volume "select ceil(extract(epoch from timestamptz '$last' - max(at)))::int from public.drill_mark")"
[[ "$lost" =~ ^[0-9]+$ && "$lost" -le 75 ]] || fail "lost '$lost' s of data, expected 75 at most"
echo "ok  $lost s of marks lost"

echo "== What must be refused"
if restore $newest_volume latest > "$log" 2>&1; then fail "it restored over a volume with data"; fi
grep -q "not empty" "$log" || fail "wrong reason: $(tail -3 "$log")"
if restore triagehub-drill-other "2026-12-24 10:42:00" > "$log" 2>&1; then fail "it took a time without an offset"; fi
grep -q "must look like" "$log" || fail "wrong reason: $(tail -3 "$log")"
if restore triagehub-drill-future "2099-01-01 00:00:00+05:30" > "$log" 2>&1; then fail "it accepted a time that the log files do not reach"; fi
grep -q "do not reach that time" "$log" || fail "wrong reason: $(tail -3 "$log")"
if BACKUP_PASSPHRASE=wrong restore triagehub-drill-other latest > "$log" 2>&1; then fail "the backup opened with a wrong passphrase"; fi
restore triagehub-drill-other latest > "$log" 2>&1 || { cat "$log" >&2; fail "the same restore with the right passphrase"; }
echo "ok  a volume with data, a time without an offset, a time in the future, a wrong passphrase"

echo "== Go live on the restored volume"
export POSTGRES_VOLUME=$at_volume
dc up -d --wait --wait-timeout 300 postgres backup > /dev/null 2>&1 || fail "the restored database is not healthy"
sql "insert into public.drill_mark default values"
dc exec -T backup pgbackrest --stanza=triagehub check > "$log" 2>&1 || { cat "$log" >&2; fail "log files are not sent after the restore"; }
sql "select pg_switch_wal()" > /dev/null
dc exec -T backup pgbackrest --stanza=triagehub check > "$log" 2>&1 || fail "log files are not sent"
echo "ok  the restored database takes writes and sends its log files"

echo "== A second loss, before any new backup"
expected="$(sql "select (select count(*) from identity.device), (select count(*) from public.drill_mark)")"
restore triagehub-drill-again latest > "$log" 2>&1 || { cat "$log" >&2; fail "the second restore"; }
got="$(copy triagehub-drill-again "select (select count(*) from identity.device), (select count(*) from public.drill_mark)")"
[[ "$got" == "$expected" ]] || fail "the second restore has '$got' (devices, marks), expected '$expected': it followed the old history"
echo "ok  it follows the new history: $got (devices, marks)"

echo "== The backup folder cannot be written"
dc exec -T -u root postgres chmod 000 /var/lib/pgbackrest/archive
sql "insert into public.drill_mark default values" > /dev/null; sql "select pg_switch_wal()" > /dev/null; sleep 2
if dc exec -T -e WAIT_SECONDS=1 backup /opt/backup/status.sh > "$log" 2>&1; then fail "the health check is green while log files wait"; fi
grep -q "wait too long" "$log" || fail "the health check gave another reason: $(tail -3 "$log")"
echo "ok  the health check turns red when log files wait"

line="point-in-time drill, $size: $lost s of data lost with the machine (target 900 s), restore to a time $at_seconds s, to the newest state $newest_seconds s (target 3600 s)"
echo "$line"
[[ -z "${GITHUB_STEP_SUMMARY:-}" ]] || echo "### $line" >> "$GITHUB_STEP_SUMMARY"
