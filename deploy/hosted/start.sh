#!/usr/bin/env bash
# Starts the hosted demo (deploy/hosted/Dockerfile, ADR 0021). Needs:
#   DATABASE_URL                 the Neon connection string of the database's admin role (pasted in the Render dashboard)
#   TRIAGEHUB_{OWNER,APP,SYSTEM}_PASSWORD   the core role passwords (render.yaml has Render generate them)
# Optional features: a missing setting turns the feature off with a log line, and the rest starts. A new setting is optional
# unless triage cannot run without it: render.yaml does not add variables to a service that already runs.
#   TRIAGEHUB_ANALYST_PASSWORD   pilot data: the data assistant and its weekly report
#   DEMO_GATE_PASSWORD           optional: a shared password for the whole site (user name "demo"); unset = open demo
# Optional: DB_SSL_MODE (VerifyFull; Disable for a local test database), PORT (Render sets it), RENDER_GIT_COMMIT and
# RENDER_EXTERNAL_URL (Render sets them).
# 1. roles (every start, idempotent)  2. migrations + seed (only when this commit hasn't run them)  3. stand-in, API, live
# feed and nginx. If any of the four stops, the container stops and Render starts it again.
set -euo pipefail

: "${DATABASE_URL:?DATABASE_URL is not set: paste the Neon connection string in the Render dashboard}"
: "${TRIAGEHUB_OWNER_PASSWORD:?}" "${TRIAGEHUB_APP_PASSWORD:?}" "${TRIAGEHUB_SYSTEM_PASSWORD:?}"
# Empty means missing, also for roles.sql, which reads the environment.
if [[ -z "${TRIAGEHUB_ANALYST_PASSWORD:-}" ]]; then
  unset TRIAGEHUB_ANALYST_PASSWORD
  echo "Feature off: pilot data. TRIAGEHUB_ANALYST_PASSWORD is not set; everything else starts"
fi
cd /opt/triagehub

# postgresql://user:password@host[:port]/database?options
rest="${DATABASE_URL#*://}"
hostpart="${rest#*@}"
hostport="${hostpart%%/*}"
db="${hostpart#*/}"
db="${db%%\?*}"
host="${hostport%%:*}"
# Neon's pooled host (PgBouncer, transaction mode) breaks the dispatcher's session work: the direct one is required.
[[ "$host" == *-pooler.* ]] && { echo "DATABASE_URL is Neon's pooled address: copy it again with Connection pooling off" >&2; exit 1; }
port=5432
[[ "$hostport" == *:* ]] && port="${hostport##*:}"
ssl="${DB_SSL_MODE:-VerifyFull}"
# psql (libpq) checks the server against the system CAs with sslrootcert=system. Only psql gets it: Npgsql would read
# PGSSLROOTCERT as a file path ("system") and fail, and with VerifyFull and no root cert it uses the system CAs anyway.
case "$ssl" in Disable) pgssl=disable; pgroot= ;; *) pgssl=verify-full; pgroot=system ;; esac
# Neon's copied string says sslmode=require, which libpq refuses next to sslrootcert=system: use our own mode instead.
admin_url="${DATABASE_URL%%\?*}?sslmode=$pgssl${pgroot:+&sslrootcert=$pgroot}"

# Npgsql: a short pool life and keepalives ride out Neon closing idle connections; the pool stays small (Neon free, 512 MB).
cs() { echo "Host=$host;Port=$port;Database=${4:-$db};Username=$1;Password=$2;SSL Mode=$ssl;Timeout=30;Command Timeout=30;Keepalive=30;Connection Lifetime=300;Connection Idle Lifetime=60;No Reset On Close=true;Maximum Pool Size=$3"; }
owner_cs="$(cs triagehub_owner "$TRIAGEHUB_OWNER_PASSWORD" 2)"
app_cs="$(cs triagehub_app "$TRIAGEHUB_APP_PASSWORD" 10)"
system_cs="$(cs triagehub_system "$TRIAGEHUB_SYSTEM_PASSWORD" 5)"
analyst_cs="" pilot_cs=""
if [[ -n "${TRIAGEHUB_ANALYST_PASSWORD:-}" ]]; then
  analyst_cs="$(cs triagehub_analyst "$TRIAGEHUB_ANALYST_PASSWORD" 2)"
  pilot_cs="$(cs triagehub_analyst "$TRIAGEHUB_ANALYST_PASSWORD" 2 "${db}_pilot")"
fi

echo "Database: roles"
# roles.sql reads the passwords from the environment (\getenv), so they never appear on a command line.
psql "$admin_url" -q -v db="$db" -f hosted/roles.sql

migrate() { # <owner connection string>
  local bundle out
  for bundle in bundles/*; do
    [[ "$bundle" == *.* ]] && continue
    echo "  $(basename "$bundle")"
    # Quiet on success; on failure show the bundle's own error (its output never echoes the connection string).
    if ! out="$("./$bundle" --connection "$1" 2>&1)"; then
      echo "Migration bundle $(basename "$bundle") failed; its last lines:" >&2
      printf '%s\n' "$out" | grep -viE 'password=|connection string' | tail -n 40 >&2
      return 1
    fi
  done
}

commit="${RENDER_GIT_COMMIT:-local-$(date +%s)}"
# psql expands :'commit' only in input it reads, not in -c, hence the echo.
done_already="$(echo "select count(*) from public.hosted_deploy where commit_sha = :'commit'" | psql "$admin_url" -qtA -v commit="$commit")"
if [[ "$done_already" != "1" ]]; then
  echo "Database: migrations"
  migrate "$owner_cs" || exit 1
  # dev-logins.sql (known passwords, one-time device codes) is not loaded, and scrub.sql removes what an older image loaded:
  # the page's own routes are the only way in.
  echo "Database: seed (sites, staff, devices)"
  PGHOST="$host" PGPORT="$port" PGDATABASE="$db" PGUSER=triagehub_system PGPASSWORD="$TRIAGEHUB_SYSTEM_PASSWORD" PGSSLMODE="$pgssl" PGSSLROOTCERT="$pgroot" \
    psql -q -v ON_ERROR_STOP=1 -f seed/dev-seed.sql -f seed/scrub.sql > /dev/null
  echo "insert into public.hosted_deploy (commit_sha) values (:'commit') on conflict do nothing" | psql "$admin_url" -q -v ON_ERROR_STOP=1 -v commit="$commit"
else
  echo "Database: commit ${commit:0:7} already migrated and seeded"
fi

public_url="${RENDER_EXTERNAL_URL:-http://localhost:${PORT}}"

# Request logging off (Warning): request lines carry URLs, and a URL may hold what somebody typed (no identifiers in logs).
services=()
quiet='Logging__LogLevel__Microsoft.AspNetCore=Warning'

env ASPNETCORE_URLS=http://127.0.0.1:5100 DOTNET_GCHeapHardLimit=0x3000000 "$quiet" dotnet ehealth/TriageHub.EhealthStandIn.dll &
services+=($!)

# Production, with Demo:Enabled: the one-tap sign-in (/api/v1/try). No screen locks by itself (ADR 0052). The dev routes stay off
# (Development only). nginx's password gate is optional: set DEMO_GATE_PASSWORD to turn it back on.
# Outbox__Listen=false: the small database keeps its few connections, so live updates come from the 1 s poll (ADR 0015 S6).
# DailyTotals__Enabled=false: the live feed writes the closed days itself, and the job would count a night that it has not filled yet.
# AI replays recorded answers only: there is no model key on the demo (ADR 0029).
env ASPNETCORE_URLS=http://127.0.0.1:5000 \
  ASPNETCORE_ENVIRONMENT="${HOSTED_ENVIRONMENT:-Production}" \
  Demo__Enabled=true \
  Auth__IdleHideSeconds__tablet=0 \
  Auth__IdleHideSeconds__desk=0 \
  Auth__IdleHideSeconds__laptop=0 \
  PublicFigures__Enabled=true \
  Ai__Mode=Replay \
  Ai__FeaturesOnByDefault=true \
  Ai__VoiceMicrophone=true \
  Ai__PaperPhotos=true \
  ConnectionStrings__Live="$app_cs" \
  ConnectionStrings__System="$system_cs" \
  ConnectionStrings__Analyst="$analyst_cs" \
  ConnectionStrings__Pilot="$pilot_cs" \
  Database__MaxPoolSize=10 \
  Outbox__Listen=false \
  DailyTotals__Enabled=false \
  Proxies__KnownProxies__0=127.0.0.1 \
  RateLimits__IpPerMinute=60 \
  Ehealth__Adapter=Http \
  Ehealth__BaseUrl=http://127.0.0.1:5100/ \
  Ehealth__PublicBaseUrl="${public_url}/ehealth/" \
  DOTNET_GCHeapHardLimit=0xC000000 \
  "$quiet" \
  dotnet api/TriageHub.Api.dll &
services+=($!)

# The live ED: all seven sites, real time; nice, so a visitor's request comes first on 0.1 CPU.
nice -n 10 env DOTNET_GCHeapHardLimit=0x6000000 dotnet synthetic/TriageHub.Synthetic.dll live --close-old true --connection "$system_cs" &
services+=($!)

# The pilot's rows (ADR 0030), once, into a database of their own: their trial weeks clash with the study's at the same site.
# The file was generated with the image and is streamed in, so it takes almost no memory here. It commits in batches, and a
# second run skips what is there. The database gets its real name at the end, so nobody reads a half-loaded pilot: until then
# the Pilot data screen says that the data is not ready.
db_there() { [[ "$(echo "select count(*) from pg_database where datname = :'p'" | psql "$admin_url" -qtA -v p="$1")" == "1" ]]; }
migrate_pilot() { DOTNET_GCHeapHardLimit=0x6000000 migrate "$(cs triagehub_owner "$TRIAGEHUB_OWNER_PASSWORD" 2 "$1")" > /dev/null; } # beside the services
load_pilot() {
  local new="${db}_pilot_loading"
  db_there "${db}_pilot" && return 0
  local login=(PGHOST="$host" PGPORT="$port" PGDATABASE="$new" PGUSER=triagehub_system
    PGPASSWORD="$TRIAGEHUB_SYSTEM_PASSWORD" PGSSLMODE="$pgssl" PGSSLROOTCERT="$pgroot")
  db_there "$new" || echo 'create database :"p"' | psql "$admin_url" -q -v ON_ERROR_STOP=1 -v p="$new" || return 1
  psql "${admin_url/\/$db\?//$new?}" -q -v db="$new" -f hosted/roles.sql || return 1
  migrate_pilot "$new" || return 1
  env "${login[@]}" psql -q -v ON_ERROR_STOP=1 -f seed/dev-seed.sql -f seed/scrub.sql > /dev/null || return 1
  gunzip -c seed/pilot-b.sql.gz | env "${login[@]}" PGOPTIONS='-c statement_timeout=0' psql -q -v ON_ERROR_STOP=1 > /dev/null || return 1
  echo 'alter database :"p" rename to :"q"' | psql "$admin_url" -q -v ON_ERROR_STOP=1 -v p="$new" -v q="${db}_pilot"
}
note() { echo "insert into public.hosted_deploy (commit_sha) values (:'m') on conflict do nothing" | psql "$admin_url" -q -v ON_ERROR_STOP=1 -v m="$1"; }
noted() { echo "select count(*) from public.hosted_deploy where commit_sha like :'m'" | psql "$admin_url" -qtA -v m="$1"; }

# The study data for the analyst (ADR 0033), once per database, in the background and after the rest: the site never waits for
# it. A load cut off by a restart starts again (arrivals that are there already are skipped), three times at most: a load that
# is too big for the server must not stop it again and again. One fixed time, so that every try writes the same rows and none
# of them is newer than the live feed's.
if [[ -n "$analyst_cs" ]]; then
  (
    renice -n 15 -p "$BASHPID" > /dev/null # visitors come first
    sleep "${PILOT_DATA_DELAY:-60}"
    # Six tries for each step: a try cut off by a restart goes on where it stopped, and one that is too big for the server
    # must not stop it again and again. A new version's queries need its views in the pilot's database too.
    if [[ "$(noted pilot-data-1)" == "0" ]]; then
      tries="$(noted 'pilot-data-1-try-%')"
      if [[ "${tries:-6}" -ge 6 ]]; then echo "Pilot data not loaded: no tries left" >&2
      elif note "pilot-data-1-try-$((tries + 1))" && load_pilot && note pilot-data-1 && note "pilot-schema-$commit"; then echo "Pilot data loaded"
      else echo "Pilot data not loaded; try $((tries + 1)) of 6" >&2; fi
    elif [[ "$(noted "pilot-schema-$commit")" == "0" ]]; then
      tries="$(noted "pilot-schema-try-$commit-%")"
      if [[ "${tries:-6}" -ge 6 ]]; then echo "Pilot data not migrated: no tries left" >&2
      elif note "pilot-schema-try-$commit-$((tries + 1))" && migrate_pilot "${db}_pilot" && note "pilot-schema-$commit"; then echo "Pilot data migrated"
      else echo "Pilot data not migrated; try $((tries + 1)) of 6" >&2; fi
    fi
    sleep "${STUDY_DATA_DELAY:-120}"
    seen="$(echo "select count(*) from public.hosted_deploy where commit_sha like 'study-data-1%'" | psql "$admin_url" -qtA)"
    done_study="$(echo "select count(*) from public.hosted_deploy where commit_sha = 'study-data-1'" | psql "$admin_url" -qtA)"
    if [[ "$done_study" == "0" && "$seen" -lt 3 ]]; then
      note "study-data-1-try-$((seen + 1))"
      if env DOTNET_GCHeapHardLimit=0x4000000 dotnet synthetic/TriageHub.Synthetic.dll load --profile study \
        --now 2026-12-22T00:00:00+05:30 --connection "$system_cs;Command Timeout=300" && note study-data-1; then
        echo "Study data loaded; the analyst's copy takes it at the next refresh"
      else
        echo "Study data not loaded; try $((seen + 1)) of 3" >&2
      fi
    fi
  ) &
fi

gate=off
if [[ -n "${DEMO_GATE_PASSWORD:-}" ]]; then
  gate='"TriageHub demo"'
  (umask 077; printf 'demo:{PLAIN}%s\n' "$DEMO_GATE_PASSWORD" > /tmp/demo-gate)
else
  : > /tmp/demo-gate
fi
sed -e "s/__PORT__/${PORT}/" -e "s/__GATE__/${gate}/" hosted/nginx.conf > /tmp/nginx.conf
nginx -c /tmp/nginx.conf -g 'daemon off;' &
services+=($!)

trap 'kill $(jobs -p) 2>/dev/null' TERM INT
# Only these four: the study data load above ends by itself.
wait -n "${services[@]}" || true
echo "A process stopped; stopping the container so Render restarts it" >&2
kill $(jobs -p) 2>/dev/null || true
exit 1
