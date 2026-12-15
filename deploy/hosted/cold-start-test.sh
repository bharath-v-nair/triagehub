#!/usr/bin/env bash
# CI and local check of the hosted image (step 1.14): a fresh Postgres 18 with a Neon-like admin (creates roles, owns the
# database, not a superuser), the image started cold against it, smoke.sh, then a restart (the commit already migrated) and
# smoke.sh again. Usage: deploy/hosted/cold-start-test.sh [image]  (builds th-hosted:ci when no image is given).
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
docker exec th-hosted-test-db psql -q -U postgres -c "create role admin login password 'test-only' createrole" -c "create database demo owner admin"
docker exec th-hosted-test-db psql -q -U postgres -d demo -c "alter schema public owner to pg_database_owner"
# Neon lets its admin role create pgvector; a plain non-superuser cannot (not a trusted extension), so the test's superuser
# stands in for that one step. roles.sql and the migration then find it already there.
docker exec th-hosted-test-db psql -q -U postgres -d demo -c "create extension if not exists vector"

run() {
  docker run -d --name th-hosted-test-app --network "$net" -p 127.0.0.1:10080:10000 \
    -e DB_SSL_MODE=Disable -e RENDER_GIT_COMMIT=ci-test \
    -e DATABASE_URL="postgresql://admin:test-only@th-hosted-test-db:5432/demo?sslmode=disable" \
    -e DEMO_GATE_PASSWORD=gate-test-only -e TRIAGEHUB_OWNER_PASSWORD=owner-test-only -e TRIAGEHUB_APP_PASSWORD=app-test-only -e TRIAGEHUB_SYSTEM_PASSWORD=system-test-only -e TRIAGEHUB_ANALYST_PASSWORD=analyst-test-only \
    "$image" > /dev/null
}

echo "== Cold start on an empty database"
run
if ! deploy/hosted/smoke.sh http://localhost:10080; then docker logs --tail 80 th-hosted-test-app; exit 1; fi
docker logs th-hosted-test-app 2>&1 | grep -E "^Database:|Live feed:" || true

echo "== Restart: the same commit skips migrations and seed, the live feed backfills without doubling"
docker rm -f th-hosted-test-app > /dev/null
run
if ! deploy/hosted/smoke.sh http://localhost:10080; then docker logs --tail 80 th-hosted-test-app; exit 1; fi
# Logs captured first: grep -q stops reading early, and under pipefail the SIGPIPE to docker logs would fail the check.
logs="$(docker logs th-hosted-test-app 2>&1)"
grep -q "already migrated and seeded" <<<"$logs" || { echo "FAIL: restart migrated again" >&2; exit 1; }
# Each arrival registered once: the backfill after a restart rewrote nothing (a second write would add a second token).
dupes="$(docker exec th-hosted-test-db psql -qtA -U postgres -d demo -c "select (select count(*) from registration.arrival) - (select count(*) from platform.outbox where type = 'ArrivalRegistered')")"
[[ "$dupes" == "0" ]] || { echo "FAIL: arrivals and their registration events differ by $dupes after restart" >&2; exit 1; }
tokens="$(docker exec th-hosted-test-db psql -qtA -U postgres -d demo -c "select max(last_no) - (select count(*) from registration.arrival a where a.site_id = c.site_id and a.token_day = c.day) from registration.token_counter c group by site_id, day order by 1 desc limit 1")"
[[ "$tokens" == "0" ]] || { echo "FAIL: token counters ran ahead of arrivals by $tokens" >&2; exit 1; }
echo "Cold-start test passed"
