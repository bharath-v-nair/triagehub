#!/usr/bin/env bash
# Cold-start smoke for the hosted demo (step 1.14). Usage: deploy/hosted/smoke.sh https://<service>.onrender.com
# Run it after a forced sleep (deploy/hosted/README.md, "Cold-start smoke"): it waits for the service to wake, then checks
# the app shell, security headers, the eHealth stand-in, the demo start screen, a doctor sign-in through its routes and a live board
# (patients at site S01, the latest arrival within the last 90 minutes, as nights are quiet). Exits non-zero on the first failure.
# Needs curl and jq. Prints no patient data: counts and times only. With the demo gate on, pass its password in
# SMOKE_GATE_PASSWORD (user name demo); it then also checks that the app refuses a visitor without it.
set -euo pipefail

base="${1:?usage: smoke.sh <base url>}"
base="${base%/}"
jar="$(mktemp)"
trap 'rm -f "$jar"' EXIT
auth=()
[[ -n "${SMOKE_GATE_PASSWORD:-}" ]] && auth=(-u "demo:$SMOKE_GATE_PASSWORD")
curl() { command curl ${auth[@]+"${auth[@]}"} "$@"; }
fail() { echo "FAIL: $*" >&2; exit 1; }
ok() { echo "ok   $*"; }

# 1. Wake: Render's free service needs about a minute after sleep; the first start after a deploy also migrates.
start=$(date +%s)
until [[ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 30 "$base/health/live")" == "200" ]]; do
  (( $(date +%s) - start > 420 )) && fail "/health/live not 200 after 7 minutes"
  sleep 5
done
ok "awake after $(( $(date +%s) - start )) s (/health/live)"

until curl -sf --max-time 30 "$base/health/ready" | grep -q Healthy; do
  (( $(date +%s) - start > 540 )) && fail "/health/ready not Healthy"
  sleep 5
done
ok "database reachable (/health/ready)"

# The gate: without the password the app answers 401; /health/ stays open for the pinger.
if [[ -n "${SMOKE_GATE_PASSWORD:-}" ]]; then
  [[ "$(command curl -s -o /dev/null -w '%{http_code}' "$base/")" == "401" ]] || fail "the app is open without the demo password"
  [[ "$(command curl -s -o /dev/null -w '%{http_code}' "$base/api/v1/try")" == "401" ]] || fail "the demo sign-in is open without the demo password"
  ok "demo gate: 401 without the password"
fi

# 2. The app shell and one hashed bundle, with the headers nginx adds.
headers="$(curl -s -D - -o /tmp/smoke-index.$$ "$base/")"
grep -qi '<app-root' /tmp/smoke-index.$$ || fail "index.html has no <app-root>"
grep -qi "frame-ancestors 'none'" <<<"$headers" || fail "no frame-ancestors header"
grep -qi 'x-content-type-options: nosniff' <<<"$headers" || fail "no nosniff header"
grep -qi 'strict-transport-security: max-age=31536000; includeSubDomains' <<<"$headers" || fail "no HSTS header"
grep -qi 'permissions-policy: camera=(), microphone=(self), geolocation=()' <<<"$headers" || fail "no Permissions-Policy header"
grep -qi 'cross-origin-opener-policy: same-origin' <<<"$headers" || fail "no Cross-Origin-Opener-Policy header"
grep -qi 'cross-origin-resource-policy: same-origin' <<<"$headers" || fail "no Cross-Origin-Resource-Policy header"
bundle="$(grep -o 'main-[A-Z0-9]\{8\}\.js' /tmp/smoke-index.$$ | head -1)"
rm -f /tmp/smoke-index.$$
[[ -n "$bundle" ]] || fail "no main bundle in index.html"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$base/$bundle")" == "200" ]] || fail "$bundle not served"
ok "app shell and $bundle"

# 3. The eHealth stand-in under /ehealth/, links rewritten.
curl -sf "$base/ehealth/" | grep -q 'href="/ehealth/' || fail "/ehealth/ page missing or links not rewritten"
ok "eHealth stand-in"

# 4. The demo's mark in the app shell, the old start address, the dev routes absent, then sign in as the S01 doctor through the demo's
# routes (double-submit XSRF cookie first) and read the board.
grep -q 'name="triagehub-demo"' <<<"$(curl -sf "$base/start")" || fail "the app shell does not have the demo's mark"
try="$(curl -s -D - -o /dev/null "$base/api/v1/try")"
grep -qi '^location: /start' <<<"$try" || fail "/api/v1/try does not open the start screen (Demo__Enabled?)"
grep -qi '^clear-site-data: "storage"' <<<"$try" || fail "/api/v1/try does not clear what an older visit left"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$base/api/v1/dev")" == "404" ]] || fail "the dev sign-in answers on the hosted demo"
ok "demo start screen; dev routes absent"
curl -s -c "$jar" -b "$jar" -o /dev/null -X POST -H 'Content-Type: application/json' -d '{}' "$base/api/v1/try/device" || true
xsrf="$(awk '$6 == "__Host-th_xsrf" { print $7 }' "$jar")"
[[ -n "$xsrf" ]] || fail "no XSRF cookie"
post() { curl -s -c "$jar" -b "$jar" -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -H "X-XSRF-TOKEN: $xsrf" -d "$2" "$base$1"; }
[[ "$(post /api/v1/try/device '{"kind":"laptop"}')" == "201" ]] || fail "device enrolment"
[[ "$(post /api/v1/try/session '{"role":"Doctor"}')" == "201" ]] || fail "doctor sign-in"
# Times may carry an offset (+05:30) or Z and fractions of a second; jq's date parser takes only whole-second Z times.
epoch='def epoch: sub("\\.[0-9]+"; "") | capture("^(?<t>.{19})(?<z>Z|[+-][0-9]{2}:[0-9]{2})$")
  | (.t + "Z" | fromdateiso8601) - (if .z == "Z" then 0 else ((.z[1:3] | tonumber) * 3600 + (.z[4:6] | tonumber) * 60) * (if .z[0:1] == "+" then 1 else -1 end) end);'
# On a fresh database the live feed builds its vitals pool, then backfills 12 hours oldest first, so the board fills with old
# arrivals before recent ones: wait until the latest is recent (90 min: nights are quiet), up to 15 minutes on 0.1 CPU.
open=0
age=99999
until (( open > 0 && age <= 90 )); do
  (( $(date +%s) - start > 900 )) && fail "the S01 board has $open open arrivals, the latest $age min old: is the live feed running?"
  sleep 10
  board="$(curl -sf -b "$jar" "$base/api/v1/board")" || fail "board not readable"
  open=$(jq '[.. | objects | select(has("arrivedAt"))] | length' <<<"$board")
  (( open > 0 )) && age=$(jq "$epoch"' [.. | objects | select(has("arrivedAt")) | .arrivedAt | epoch] | (now - max) / 60 | floor' <<<"$board")
done
ok "board: $open open arrivals at S01, the latest arrived $age min ago"
echo "Smoke passed in $(( $(date +%s) - start )) s"
