#!/usr/bin/env bash
# Writes the memory of the API and the database, the open database connections and the database size of the load stack
# (compose project th-load) to a CSV file, every 30 s, until it is stopped or MAX_MINUTES passed. Usage: sample.sh out.csv
set -euo pipefail
out="${1:?usage: sample.sh out.csv}"
project="${PROJECT:-th-load}"
end=$((SECONDS + ${MAX_MINUTES:-130} * 60))
echo "time,api_mb,postgres_mb,app_connections,system_connections,idle_in_transaction,db_mb" > "$out"
mb() { docker stats --no-stream --format '{{.MemUsage}}' "$1" | awk '{ v=$1; n=v+0; if (v ~ /GiB/) n*=1024; if (v ~ /KiB/) n/=1024; printf "%.0f", n }'; }
while (( SECONDS < end )); do
  sql="$(docker exec "$project-postgres-1" psql -U postgres -d triagehub -qtAF, -c "select count(*) filter (where usename = 'triagehub_app'), count(*) filter (where usename = 'triagehub_system'), count(*) filter (where state = 'idle in transaction' and now() - state_change > interval '10 s'), pg_database_size('triagehub') / 1048576 from pg_stat_activity")" || sql=",,,"
  echo "$(date +%H:%M:%S),$(mb "$project-api-1"),$(mb "$project-postgres-1"),$sql" >> "$out"
  sleep "${EVERY:-30}"
done
