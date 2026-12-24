#!/usr/bin/env bash
# N15 and N16: kills the API, or restarts the database, while peak.js runs against the load stack (project th-load), and
# measures how long nobody was served. Usage: restart.sh api|postgres. It asks /health/ready 5 times a second.
# It starts the API again itself at once, so the time is the start-up time; noticing the crash is the job of the platform.
# Lost records are counted by the caller: k6's successful writes against the rows in the database (tools/load/README.md).
set -euo pipefail
what="${1:?usage: restart.sh api|postgres}"
project="${PROJECT:-th-load}"
url="${BASE_URL:-http://127.0.0.1:18080}/health/ready"
now() { python3 -c 'import time; print(time.time())'; }
up() { curl -fsS -m 1 -o /dev/null "$url" 2>/dev/null; }
up || { echo "the stack is not ready before the test" >&2; exit 2; }
start="$(now)"
case "$what" in
  api) docker kill "$project-api-1" > /dev/null; docker start "$project-api-1" > /dev/null ;;
  postgres) docker restart -t 0 "$project-postgres-1" > /dev/null ;;
  *) echo "api or postgres" >&2; exit 2 ;;
esac
until up; do
  python3 -c "import sys; sys.exit($(now) - $start > 120)" || { echo "not back after 120 s" >&2; exit 1; }
  sleep 0.2
done
python3 -c "print(f'$what: serving again after {$(now) - $start:.1f} s')"
