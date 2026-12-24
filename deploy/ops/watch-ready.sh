#!/usr/bin/env bash
# Is TriageHub up, seen from outside? Tells a person once when it stops answering, every hour while it is down, and once when
# it is back. Run it every 2 minutes on ANOTHER machine (a dead server cannot report itself): crontab lines in docs/runbook.md § 1.
#   watch-ready.sh https://triage.example.org
# It asks <address>/health/ready, which needs the web server, the API and the database, and it checks the certificate.
#   ALERT_URL    a chat webhook that takes {"text": "..."}. Empty: print only (cron or CI then reports exit code 1).
#   GRACE  (60)  seconds of trouble before it counts as down, so a restart of a second wakes nobody. At most 90 with a run every
#                2 minutes, or two runs overlap
#   REMIND (3600) seconds between messages while it stays down
#   STATE        a file that remembers "down since"; by default one per address in ~/.local/state/triagehub
# Exit code: 0 up, 1 down, 2 used wrongly or the message could not be sent (it is then tried again at the next run).
set -uo pipefail

base="${1:-}"; base="${base%/}"
[[ "$base" == http://* || "$base" == https://* ]] || { echo "usage: watch-ready.sh https://<address>" >&2; exit 2; }
[[ "$base" != *[\"\\[:space:]]* ]] || { echo "the address must not contain quotes, backslashes or spaces" >&2; exit 2; }
grace="${GRACE:-60}"; remind="${REMIND:-3600}"; step="${STEP:-5}"
state="${STATE:-${XDG_STATE_HOME:-${HOME:-/var/tmp}/.local/state}/triagehub/${base//[^a-zA-Z0-9.]/_}}"

now() { date +%s; }
clock() { date '+%d %b %H:%M %Z'; }

# A watcher that cannot remember must still speak: it then says so, and repeats itself at every run.
forgets=""
remember() {
  { mkdir -p "$(dirname "$state")" && printf '%s\n' "$1" > "$state.new" && mv "$state.new" "$state"; } 2>/dev/null ||
    forgets=" (This watcher cannot write $(printf '%s' "$state" | tr -cd 'a-zA-Z0-9._/ -'), so it repeats this message.)"
}

send() {
  local text="$1$forgets" code
  echo "$text"
  [[ -n "${ALERT_URL:-}" ]] || return 0
  # The address of a webhook is a secret: through a file handle, not on the command line where `ps` shows it. A redirect is no
  # delivery, so only a 2xx answer counts.
  code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 15 -H 'Content-Type: application/json' --data "{\"text\": \"$text\"}" -K <(printf 'url = "%s"\n' "$ALERT_URL"))"
  [[ "$code" == 2?? ]] || { echo "the message could not be sent (answer $code)" >&2; exit 2; }
}

# Prints nothing when ready, otherwise what is wrong.
problem() {
  local answer code body
  answer="$(curl -s --max-time 10 -w '\n%{http_code}' "$base/health/ready")"
  case $? in
    0) ;;
    6) echo "the name is not found"; return ;;
    7) echo "nothing listens there"; return ;;
    28) echo "no answer in 10 seconds"; return ;;
    35 | 51 | 58 | 60) echo "the certificate or the HTTPS connection is not accepted"; return ;;
    *) echo "the connection broke"; return ;;
  esac
  code="${answer##*$'\n'}"; body="${answer%$'\n'*}"
  [[ "$code" == 200 && "$body" == Healthy ]] && return
  [[ "$code" == 503 && "$body" == Unhealthy ]] && echo "the app answers but cannot use its database" || echo "unexpected answer ($code)"
}

# What the last run left: down since (seconds, and as a person reads it), and when the last message went out. Anything odd is ignored.
since=""; clock_since=""; sent=""
[[ -r "$state" ]] && IFS='|' read -r since clock_since sent < "$state"
start="$(now)"
past() { [[ "$1" =~ ^[1-9][0-9]{0,11}$ ]] && (( $1 <= start )); }
past "$since" || { since=""; clock_since=""; }
past "$sent" || sent=0
clock_since="$(printf '%s' "$clock_since" | tr -cd 'a-zA-Z0-9 :+-')"

# One good answer is enough while all is well. After trouble it takes three in a row, so an app that answers now and then is down.
need=1; good=0; [[ -n "$since" ]] && need=3
while :; do
  wrong="$(problem)"
  if [[ -z "$wrong" ]]; then
    good=$((good + 1)); (( good >= need )) && break
  else
    need=3; good=0; (( $(now) - start >= grace )) && break
  fi
  sleep "$step"
done

if [[ -z "$wrong" ]]; then
  [[ -n "$since" ]] || exit 0
  # Sent first: if the message fails, the next run tries again.
  send "TriageHub is back: $base. It was down for about $(( ($(now) - since + 30) / 60 )) minutes, since $clock_since."
  remember ""
  exit 0
fi

[[ -n "$since" ]] || { since="$start"; clock_since="$(clock)"; sent=0; }
if (( $(now) - sent >= remind )); then
  # Kept before the message goes out too, so a failed message does not lose the start of the fault.
  remember "$since|$clock_since|0"
  send "TriageHub is DOWN: $base: $wrong. Since $clock_since. Start with section 1 of docs/runbook.md. Tablets already signed in keep saving entries and send them later. For everything else use paper."
  remember "$since|$clock_since|$(now)"
else
  echo "still down since $clock_since: $wrong"
fi
exit 1
