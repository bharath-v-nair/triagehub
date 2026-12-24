#!/usr/bin/env bash
# The backup service: looks every 10 minutes whether a backup is due. A failed one is tried again at the next look, and
# status.sh (the health check) turns red when none has worked for 26 hours.
set -uo pipefail
br() { pgbackrest --stanza=triagehub "$@"; }

until br stanza-create && br check; do echo "backup: not ready, trying again" >&2; sleep 5; done

# A backup with a damaged page counts here, or a new full one would start every 10 minutes and fill the disk; status.sh does not count it.
age_hours() { # age_hours <full|any>: hours since the newest backup of that kind; 999999 when there is none
  br info --output=json | jq -r --arg kind "$1" '
    [.[0].backup[]? | select($kind == "any" or .type == "full") | .timestamp.stop] | max
    | if . == null then 999999 else ((now - .) / 3600 | floor) end'
}

while true; do
  kind=""
  if (( $(age_hours full) >= 168 )); then kind=full; elif (( $(age_hours any) >= 24 )); then kind=incr; fi
  if [[ -n "$kind" ]]; then
    if br --type="$kind" backup; then echo "backup: $kind done $(date -u +%FT%TZ)"; else echo "backup: $kind FAILED" >&2; fi
  fi
  sleep 600
done
