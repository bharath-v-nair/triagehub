# Practice incident: the database stopped at peak load

**Practice, not a real outage.** 24 Dec 2026, on a load-test stack on one laptop, with demo data only. We stopped the database on purpose to see what staff would notice and whether a triage can get lost. All times and counts are from the logs and the load tool of that run.

| | |
|---|---|
| Severity | would be high in a hospital: no screen loads while it lasts |
| Users saw | errors for less than 1 second, slow answers (up to 1.0 s) in the next second |
| Records lost | **0** of 334 confirmed arrivals and 334 confirmed triages |
| Failed requests | 12 of 3,339 (0.36%): 10 reads, 1 registration, 1 triage |
| Setup | 25 requests/s for 2 minutes, 120 days × 7 sites of demo data (about 138,000 arrivals), MacBook Air M4, load average 7 on 10 cores |

## Timeline (IST, from the database and API logs)
| Time | What happened |
|---|---|
| 16:25:41.15 | The database gets a stop signal with no time to finish, and ends open transactions |
| 16:25:41.21 | First failed request: the API logs `57P01 terminating connection due to administrator command` |
| 16:25:41.46 | The health check `/health/ready` turns unhealthy |
| 16:25:41.49 | The database starts again and finds that it "was not properly shut down" |
| 16:25:41.51 | The outbox dispatcher logs an error and tries again later |
| 16:25:41.60 | Recovery from the write-ahead log (the list of changes written before each answer) |
| 16:25:41.65 | Ready for connections, 0.5 s after the stop |
| 16:25:42 | Requests succeed again; the slowest takes 1.0 s while connections are opened anew |
| 16:25:43 | Answer times are back to normal (under 50 ms) |

## Why nothing was lost
- The API answers "saved" only after the database has committed. The database writes each commit to its log first, and replayed that log at the start.
- The failed registration and the failed triage were never confirmed. Their rows are not in the database, so nobody was told "saved" wrongly.
- A tablet keeps a save in its own queue and sends it again after a 5xx answer (`web/src/app/core/sync/error-class.ts`). The same id makes a second send harmless. The load tool does not send again, so this run did not test that part; the sync tests do.
- The audit chain had no gap or break afterwards (`audit.chain_problems()` returned nothing).

## The same test with the API
Killed at the same load, earlier that day: ready again 1.2 s later, 20 of 3,382 requests failed (502 from the web server) within about 1 second, 376 of 376 confirmed arrivals and triages in the database. The slowest answer after the start took 1.3 s.

## What went well
- No person had to act: the API opened new connections by itself.
- The health check showed the fault within 0.3 s.

## What did not, and what to do
| Finding | Action | State |
|---|---|---|
| Nobody would have been told. The health check knew, but nothing watches it | A scheduled check of `/health/ready` with an alert (runbook § 1) | done 25 Dec: `deploy/ops/watch-ready.sh`; hourly on the hosted demo. A stop as short as this one stays silent on purpose |
| The API answers 500 for a lost database connection. 503 would say "try again" and keep real program errors apart in the logs | Map connection faults to 503 with `Retry-After` | done 25 Dec: `DatabaseUnavailableHandler`, one warning in the log and no stack trace |
| The restart here was immediate, by our script. A real fault also needs time to be noticed, and a server that is gone needs a restore | Do not quote 0.7 s as the recovery time of a hospital. The restore drill (runbook § 6) is the longer case | noted |

## The same stop after the changes (25 Dec 2026)
20 of 3,377 requests failed within 1 second, all with 503 and none with 500, and 371 of 371 confirmed arrivals and triages were stored. A stop of two minutes sent one alert after 61 seconds and one all-clear. Numbers: `docs/nfr.md`.

## Repeat it
`tools/load/README.md`, `peak.js` with `restart.sh postgres` or `restart.sh api` after 45 seconds.
