#!/usr/bin/env bash
# CI and local check of the hosted image (step 1.14): a fresh Postgres 18 with a Neon-like admin (creates roles, owns the
# database, not a superuser), the image started cold against it, smoke.sh, then a restart (the commit already migrated) and
# smoke.sh again. The first start has no analyst password: a missing optional setting turns off its feature, not the demo.
# Usage: deploy/hosted/cold-start-test.sh [image]  (builds th-hosted:ci when no image is given).
# Test-only passwords; nothing here is used anywhere else.
set -euo pipefail
export SMOKE_GATE_PASSWORD=gate-test-only

image="${1:-}"
if [[ -z "$image" ]]; then
  image=th-hosted:ci
  docker build -q -f deploy/hosted/Dockerfile -t "$image" . > /dev/null
fi

net=th-hosted-test
cleanup() { docker rm -f th-hosted-test-app th-hosted-test-db > /dev/null 2>&1 || true; docker network rm "$net" > /dev/null 2>&1 || true; }
trap cleanup EXIT
cleanup
docker network create "$net" > /dev/null
docker run -d --name th-hosted-test-db --network "$net" -e POSTGRES_PASSWORD=test-only pgvector/pgvector:pg18 > /dev/null
for _ in $(seq 1 60); do docker exec th-hosted-test-db pg_isready -h 127.0.0.1 -U postgres > /dev/null 2>&1 && break; sleep 1; done
docker exec th-hosted-test-db psql -q -U postgres -c "create role admin login password 'test-only' createrole createdb" -c "create database demo owner admin"
docker exec th-hosted-test-db psql -q -U postgres -d demo -c "alter schema public owner to pg_database_owner"
# Neon lets its admin role create pgvector; a plain non-superuser cannot (not a trusted extension), so the test's superuser
# stands in for that one step, also for the pilot's own database (template1). roles.sql then finds it already there.
docker exec th-hosted-test-db psql -q -U postgres -d template1 -c "create extension if not exists vector" -c "alter schema public owner to pg_database_owner"
docker exec th-hosted-test-db psql -q -U postgres -d demo -c "create extension if not exists vector"

# Extra docker arguments (more settings) go in "$@". The memory limit is the free server's, without swap.
run() {
  docker run -d --name th-hosted-test-app --memory 512m --memory-swap 512m --network "$net" -p 127.0.0.1:10080:10000 \
    -e DB_SSL_MODE=Disable -e RENDER_GIT_COMMIT=ci-test \
    -e DATABASE_URL="postgresql://admin:test-only@th-hosted-test-db:5432/demo?sslmode=disable" \
    -e DEMO_GATE_PASSWORD=gate-test-only -e TRIAGEHUB_OWNER_PASSWORD=owner-test-only -e TRIAGEHUB_APP_PASSWORD=app-test-only -e TRIAGEHUB_SYSTEM_PASSWORD=system-test-only "$@" \
    "$image" > /dev/null
}

# What the Pilot data screen asks when it opens, as the doctor smoke.sh signs in.
pilot_data() {
  local jar xsrf base=http://localhost:10080
  jar="$(mktemp)"
  local c=(curl -s -u "demo:$SMOKE_GATE_PASSWORD" -c "$jar" -b "$jar" -H 'Content-Type: application/json')
  "${c[@]}" -o /dev/null -X POST -d '{}' "$base/api/v1/try/device"
  xsrf="$(awk '$6 == "__Host-th_xsrf" { print $7 }' "$jar")"
  "${c[@]}" -o /dev/null -H "X-XSRF-TOKEN: $xsrf" -X POST -d '{"kind":"laptop"}' "$base/api/v1/try/device"
  "${c[@]}" -o /dev/null -H "X-XSRF-TOKEN: $xsrf" -X POST -d '{"role":"Doctor"}' "$base/api/v1/try/session"
  # The report signs in to the pilot's database as the analyst, so a wrong password shows here too.
  "${c[@]}" "$base/api/v1/ai/data/status" | jq -r .available
  "${c[@]}" "$base/api/v1/ai/data/report?week=12" | jq -r .outcome
  rm -f "$jar"
}
expect_pilot_data() {
  local got
  got="$(pilot_data | paste -sd ' ' -)"
  [[ "$got" == "$1" ]] || { echo "FAIL: pilot data (available, report) is '$got', expected $1" >&2; exit 1; }
  echo "ok  pilot data (available, report): $got"
}

echo "== Cold start on an empty database, without the optional analyst password"
run
if ! deploy/hosted/smoke.sh http://localhost:10080; then docker logs --tail 80 th-hosted-test-app; exit 1; fi
logs="$(docker logs th-hosted-test-app 2>&1)"
grep -E "^Database:|^Feature off:|Live feed:" <<<"$logs" || true
grep -q "^Feature off: pilot data" <<<"$logs" || { echo "FAIL: no log line for the missing analyst password" >&2; exit 1; }
expect_pilot_data "false unavailable"

echo "== Restart with the analyst password: the same commit skips migrations and seed, the live feed backfills without doubling"
docker rm -f th-hosted-test-app > /dev/null
run -e TRIAGEHUB_ANALYST_PASSWORD=analyst-test-only -e PILOT_DATA_DELAY=100000
if ! deploy/hosted/smoke.sh http://localhost:10080; then docker logs --tail 80 th-hosted-test-app; exit 1; fi
# Logs captured first: grep -q stops reading early, and under pipefail the SIGPIPE to docker logs would fail the check.
logs="$(docker logs th-hosted-test-app 2>&1)"
grep -q "already migrated and seeded" <<<"$logs" || { echo "FAIL: restart migrated again" >&2; exit 1; }
expect_pilot_data "true unavailable" # its database is made in the background, not yet here
# Each arrival registered once: the backfill after a restart rewrote nothing (a second write would add a second token).
dupes="$(docker exec th-hosted-test-db psql -qtA -U postgres -d demo -c "select (select count(*) from registration.arrival) - (select count(*) from platform.outbox where type = 'ArrivalRegistered')")"
[[ "$dupes" == "0" ]] || { echo "FAIL: arrivals and their registration events differ by $dupes after restart" >&2; exit 1; }
tokens="$(docker exec th-hosted-test-db psql -qtA -U postgres -d demo -c "select max(last_no) - (select count(*) from registration.arrival a where a.site_id = c.site_id and a.token_day = c.day) from registration.token_counter c group by site_id, day order by 1 desc limit 1")"
[[ "$tokens" == "0" ]] || { echo "FAIL: token counters ran ahead of arrivals by $tokens" >&2; exit 1; }

echo "== Restart: the pilot's and the study's data load once, and the site stays up when the load ends"
load_study() {
  docker rm -f th-hosted-test-app > /dev/null
  run -e TRIAGEHUB_ANALYST_PASSWORD=analyst-test-only -e PILOT_DATA_DELAY=0 -e STUDY_DATA_DELAY=0
}
study_rows() { docker exec th-hosted-test-db psql -qtA -U postgres -d demo -c "select count(*) from registration.arrival where token_day < current_date - 7"; }
load_study
for _ in $(seq 1 240); do docker logs th-hosted-test-app 2>&1 | grep "^Study data" > /dev/null && break; sleep 2; done
logs="$(docker logs th-hosted-test-app 2>&1)"
grep -q "^Pilot data loaded" <<<"$logs" || { echo "FAIL: pilot data not loaded" >&2; tail -n 20 <<<"$logs" >&2; exit 1; }
grep -q "^Study data loaded" <<<"$logs" || { echo "FAIL: study data not loaded" >&2; grep -a -A 8 -E "^(Unhandled exception|Out of memory|Fatal error|Study data not)" <<<"$logs" >&2; tail -n 20 <<<"$logs" >&2; exit 1; }
if ! deploy/hosted/smoke.sh http://localhost:10080; then docker logs --tail 80 th-hosted-test-app; exit 1; fi
expect_no_kills() {
  local kills
  kills="$(docker exec th-hosted-test-app awk '$1 == "oom_kill" { print $2 }' /sys/fs/cgroup/memory.events)"
  [[ "$kills" == "0" ]] || { echo "FAIL: ${kills:-unknown number of} processes stopped by the 512 MB memory limit" >&2; exit 1; }
}
expect_no_kills
rows="$(study_rows)"
expect_pilot_data "true ran"
pilot_rows() { docker exec th-hosted-test-db psql -qtA -U postgres -d demo_pilot -c "select count(*) from registration.arrival"; }
pilot="$(pilot_rows)"
[[ "$pilot" -gt 30000 ]] || { echo "FAIL: only $pilot pilot arrivals" >&2; exit 1; }
[[ "$rows" -gt 5000 ]] || { echo "FAIL: only $rows study arrivals" >&2; exit 1; }
load_study
if ! deploy/hosted/smoke.sh http://localhost:10080; then docker logs --tail 80 th-hosted-test-app; exit 1; fi
logs="$(docker logs th-hosted-test-app 2>&1)"
! grep -q "^Loaded \|^Pilot data" <<<"$logs" && [[ "$(study_rows)" == "$rows" && "$(pilot_rows)" == "$pilot" ]] || { echo "FAIL: the study or pilot data was loaded again" >&2; exit 1; }
expect_pilot_data "true ran"

echo "== A new version migrates the pilot's database too, beside the running site"
docker rm -f th-hosted-test-app > /dev/null
run -e TRIAGEHUB_ANALYST_PASSWORD=analyst-test-only -e PILOT_DATA_DELAY=0 -e RENDER_GIT_COMMIT=ci-next
for _ in $(seq 1 90); do docker logs th-hosted-test-app 2>&1 | grep "^Pilot data" > /dev/null && break; sleep 2; done
logs="$(docker logs th-hosted-test-app 2>&1)"
grep -q "^Pilot data migrated" <<<"$logs" || { echo "FAIL: pilot data not migrated" >&2; tail -n 20 <<<"$logs" >&2; exit 1; }
if ! deploy/hosted/smoke.sh http://localhost:10080; then docker logs --tail 80 th-hosted-test-app; exit 1; fi
expect_no_kills
expect_pilot_data "true ran"
echo "ok  pilot data: $pilot arrivals, $(docker exec th-hosted-test-db psql -qtA -U postgres -c "select pg_size_pretty(pg_database_size('demo_pilot'))"), loaded once"
echo "ok  study data: $rows arrivals, loaded once; both databases $(docker exec th-hosted-test-db psql -qtA -U postgres -c "select pg_size_pretty(pg_database_size('demo') + pg_database_size('demo_pilot'))")"
echo "Cold-start test passed"
