#!/usr/bin/env bash
# Next to a long k6 run: closes the load patients that are not among the newest KEEP (default 100), every 15 s, until it is stopped.
# The profiles never close a patient, so without this the open board grows for the whole run, which no hospital's board does.
set -euo pipefail
project="${PROJECT:-th-load}"
while true; do
  docker exec "$project-postgres-1" psql -U postgres -d triagehub -qtAc "
    update triage.arrival_state s set status = 'closed', stage = 'closed'
     where s.status <> 'closed' and s.arrival_id in (
       select a.id from registration.arrival a join registration.patient p on p.id = a.patient_id
         join triage.arrival_state o on o.arrival_id = a.id and o.status <> 'closed'
        where p.name like 'Load%' order by a.arrived_at desc offset ${KEEP:-100})"
  sleep 15
done
