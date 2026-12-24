#!/usr/bin/env bash
# Is TriageHub up, seen from outside? Tells a person once when it stops answering, every hour while it is down, and once when
# it is back. Run it every 2 minutes on ANOTHER machine (a dead server cannot report itself), for example with cron:
#   */2 * * * * ALERT_URL='https://...' /opt/triagehub/watch-ready.sh https://triage.example.org
# It asks <address>/health/ready, which needs the web server, the API and the database, and it checks the certificate.
#   ALERT_URL    a chat webhook that takes {"text": "..."}. Empty: print only (cron or CI then reports exit code 1).
#   GRACE  (60)  seconds of no good answer before it counts as down, so a restart of a second wakes nobody
#   REMIND (3600) seconds between messages while it stays down
#   STATE        a file that remembers "down since"; by default one per address in ~/.local/state/triagehub
# Exit code: 0 up, 1 down, 2 used wrongly or the message could not be sent (it is then tried again at the next run).
set -uo pipefail

base="${1:-}"; base="${base%/}"
[[ "$base" == http://* || "$base" == https://* ]] || { echo "usage: watch-ready.sh https://<address>" >&2; exit 2; }
[[ "$base" != *[\"\\[:space:]]* ]] || { echo "the address must not contain quotes, backslashes or spaces" >&2; exit 2; }
grace="${GRACE:-60}"; remind="${REMIND:-3600}"
state="${STATE:-${XDG_STATE_HOME:-$HOME/.local/state}/triagehub/${base//[^a-zA-Z0-9.]/_}}"
mkdir -p "$(dirname "$state")" && touch "$state" || { echo "cannot write $state" >&2; exit 2; }

now() { date +%s; }
clock() { date '+%d %b %H:%M %Z'; }

send() {
  echo "$1"
  [[ -n "${ALERT_URL:-}" ]] || return 0
  # The address of a webhook is a secret: through a file handle, not on the command line where `ps` shows it.
  curl -sf -o /dev/null --max-time 15 -H 'Content-Type: application/json' --data "{\"text\": \"$1\"}" -K <(printf 'url = "%s"\n' "$ALERT_URL") ||
    { echo "the message could not be sent" >&2; exit 2; }
}

# Prints nothing when ready, otherwise what is wrong.
problem() {
  local answer code
  answer="$(curl -s --max-time 10 -w '\n%{http_code}' "$base/health/ready")"
  case $? in
    0) ;;
    6) echo "the name is not found"; return ;;
    7) echo "nothing listens there"; return ;;
    28) echo "no answer in 10 seconds"; return ;;
    35 | 51 | 58 | 60) echo "the certificate or the HTTPS connection is not accepted"; return ;;
    *) echo "the connection broke"; return ;;
  esac
  code="${answer##*$'\n'}"
  [[ "$code" == 200 && "${answer%$'\n'*}" == Healthy ]] && return
  [[ "$code" == 503 ]] && echo "the app answers, its database does not (503)" || echo "unexpected answer ($code)"
}

start="$(now)"
wrong="$(problem)"
while [[ -n "$wrong" ]] && (( $(now) - start < grace )); do
  sleep 5
  wrong="$(problem)"
done

since=""; clock_since=""; sent=0
IFS='|' read -r since clock_since sent < "$state"

if [[ -z "$wrong" ]]; then
  [[ -z "$since" ]] || send "TriageHub is back: $base. It was down for about $(( ($(now) - since + 30) / 60 )) minutes, since $clock_since."
  : > "$state"
  exit 0
fi

[[ -n "$since" ]] || { since="$start"; clock_since="$(clock)"; sent=0; }
if (( $(now) - sent >= remind )); then
  # Kept before the message goes out too, so a failed message does not lose the start of the fault.
  echo "$since|$clock_since|0" > "$state"
  send "TriageHub is DOWN: $base: $wrong. Since $clock_since. Start with section 1 of docs/runbook.md. The wards keep working: tablets store entries, paper is the fallback."
  echo "$since|$clock_since|$(now)" > "$state"
else
  echo "still down since $clock_since: $wrong"
fi
exit 1
