# Non-functional requirements

25 Oct 2026. Each requirement is a number with the test or monitor that proves it. "Prod" = KSDC production shape; "demo" = Mac / free link. Load figures assume **500 arrivals/day per site** (safe margin over the ~260/day estimate for the largest site, `internal research notes`).

## Load model
| Input | Value | Source |
|---|---|---|
| Sites | 7 (scalability test to 28) | trial |
| Arrivals / day / site | 500 planning (Sunday +45%) | Kannur anchor scaled by OP volume, rounded up |
| Busiest hour | 2.5× the average hour, mornings | Kannur study, North India 09:00–12:00 |
| Requests per arrival | ~60 (registration, 1–4 triages, board/list reads, display, sync) | estimate; replaced by measured value after Phase 1 |
| **Planned peak** | **25 req/s** across all sites | 3,500/day × 2.5 ÷ 24 h × 60 ÷ 3,600 ≈ 6, ×4 safety for bursts |
| Devices | ~8 per site (~56) + ~10 central; ~300 staff accounts | estimate |
| Data volume | 2 years × 7 sites ≈ 2.6 M arrivals, ~6 M triages | 3,500 × 730 |

## Requirements
| ID | Requirement | Target | Proven by |
|---|---|---|---|
| **Performance** | | | |
| N1 | Write API latency at peak | p95 < 300 ms, p99 < 800 ms | k6 peak profile (25 req/s, 30 min) on the Mac (measured: § Measured load results) |
| N2 | Read API latency (board, lists) at peak | p95 < 500 ms | k6 peak profile (measured: § Measured load results) |
| N3 | Stress | ≥ 250 req/s with p95 < 1 s and < 1% errors; breaking point and cause recorded | k6 stress profile, ramp until failure (measured: § Measured load results) |
| N4 | Spike (Pooram-style: one site at 5× for 1 h) | no errors from other sites; p95 < 1 s | k6 spike profile (measured: § Measured load results) |
| N5 | Soak (Phase 3) | 2 h at peak: memory growth < 10%, no DB connection leak, p95 stable | k6 soak + ops view metrics |
| N6 | Volume (Phase 3) | dashboard queries on 2 years × 7 sites p95 < 2 s; board load < 500 ms | volume test on full dataset; slow-query log |
| N7 | Scalability (Phase 3) | 28 sites at the same per-site load stay within N1–N2 on one API instance, or the limit is documented | k6 scalability runs (7 → 14 → 28) |
| N8 | Live update delay | board/display reflect a confirmed triage within 2 s p95 | Playwright two-browser test with timestamps; SignalR metric |
| N9 | Page load (tablet, throttled 4G, mid-range CPU) | LCP < 2.5 s first visit, < 1 s repeat (cached shell); Lighthouse performance ≥ 90 on sign-in, registration, triage, board | Lighthouse CI per PR |
| N10 | Local (offline) save | triage saved to the device in < 100 ms | Playwright with network off |
| **Offline and sync** | | | |
| N11 | Offline duration | 30 min offline (target capacity 4 h / 200 commands) with zero lost or duplicated records | offline chaos test |
| N12 | Sync after reconnect | 100 queued commands synced in < 30 s | offline chaos test |
| N13 | Duplicates, out-of-order, conflicting edits | 0 duplicates; conflicts flagged, never silently merged | sync chaos suite (ADR 0005) |
| **Reliability** | | | |
| N14 | Availability (production target; not measurable on the demo) | 99.5% monthly (≤ 3.6 h down), ED is 24×7; paper Triage Format is the documented fallback | uptime monitor; runbook drill |
| N15 | Recovery from API crash under load | serving again < 30 s; 0 lost triage records | resilience test (kill container during k6) |
| N16 | Database restart under load | clients recover without user action; 0 lost records | resilience test |
| N17 | Backup | prod RPO 15 min (WAL archiving), RTO 1 h; demo RPO 24 h | two restore drills in CI, a dump and a restore to a chosen second, timed (runbook § 6, ADR 0047) |
| **Security** | | | |
| N18 | Session | idle hide ≤ device setting (ADR 0009); server re-auth after 15 min idle (CERT-In §5.6.1) | integration test with clock control |
| N19 | Site isolation | 0 cross-site rows for site roles on every endpoint; every site-scoped table has an RLS policy | isolation tests in CI (ADR 0006) |
| N20 | Vulnerabilities | 0 high/critical in dependency, container and ZAP baseline scans | CI gates |
| N21 | Verification standard | OWASP ASVS 5.0 Level 2 controls covered or listed as gaps | checklist in `docs/security/threat-model.md` |
| N22 | Transport | TLS 1.2+ everywhere, HSTS | ZAP / config test |
| **Privacy** | | | |
| N23 | No identifiers in logs or traces | 0 matches for planted names / UHIDs / phones | log scan test after an e2e run |
| N24 | Reporting copy | no direct identifiers; ages banded; exact dates only in the access-controlled trial release (data-protection §5); cells < 5 suppressed | de-identification tests on the reporting views |
| N25 | Data location (prod) | all data in India (KSDC); AI calls never carry identifiable data | architecture review; AI guardrail tests (ADR 0013) |
| **Usability and accessibility** | | | |
| N26 | Time to record | registration ≤ 30 s, Green triage ≤ 60 s, re-triage ≤ 45 s | timed usability drill with scripted synthetic cases |
| N27 | Accessibility | WCAG 2.2 AA; touch targets ≥ 48 px on tablet screens; status never by colour alone | axe in e2e tests; manual check per phase |
| N28 | Display readability | token readable at 5 m on a 43" screen (token text ≥ 8% of screen height) | visual check in device frame |
| N29 | Devices | Chrome current on Android 14 (Tab Active5); Chrome/Edge on Windows 10/11; display browser in kiosk mode | Playwright device projects |
| **Clinical correctness** | | | |
| N30 | Rules | 100% of golden cases pass in both .NET and browser evaluators | CI (ADR 0007) |
| N31 | Re-triage reminders | a due re-triage appears on the list within 60 s of its due time | integration test with clock control |
| **Audit** | | | |
| N32 | Coverage | every write and every cross-site read produces an audit row; hash chain verifies nightly | integration test; nightly job alert |
| **Operations and cost** | | | |
| N33 | Observability | every request traced with a correlation id; alert when the oldest unsynced command on any device is > 10 min old | ops view; alert test |
| N34 | CI | pull-request pipeline < 10 min; within GitHub's free minutes | CI timing |
| N36 | Log retention | security and audit logs kept ≥ 1 year, in India (DPDP Rule 6; CERT-In minimum 180 days) | retention config test; backup check |
| N37 | Clock sync | servers synced to NIC/NPL NTP (CERT-In 2022) | deployment check; ops view clock-skew metric |
| N38 | Incident reporting | CERT-In report within 6 h; DPDP Board and affected people without delay, details within 72 h | runbook drill (playbook C5) |
| N39 | Record retention | trial records ≥ 3 years after study end, configurable to 5 (ICMR 2017 §4.13) | retention config; data protection plan |
| N40 | Cold start (hosted link) | snapshot tour visible < 2 s; live data < 90 s after a forced sleep | scripted cold-start smoke |
| N41 | Rate limits | sign-in/resume/enrolment 10/min per IP; writes 120/min per device; reads 600/min per device | integration tests |
| N42 | Clock skew | skew > 2 min flagged and server-corrected | integration test with a skewed device clock |
| N35 | Cost | ₹0/month hosting; AI only from capped prepaid credit | monthly cost check (playbook C6) |

## Measured load results

11 Dec 2026, local only (never the hosted demo). Machine: MacBook Air M4, 16 GB, Docker Desktop VM (10 CPUs, 8 GB) running API, web proxy and PostgreSQL 18 together, k6 in a fourth container on the same Mac. Data: 120 days × 7 sites of synthetic arrivals (about 137,000 arrivals, 376 MB) plus the demo day. Profiles: `tools/load/` (how to run: `tools/load/README.md`). Traffic: each iteration is either a board read (1 request, 88%) or register + triage (2 requests, 12%), so "req/s" below means iterations per second (about 28 actual requests/s at the planned 25); one signed-in nurse on one tablet; per-device rate limits raised for the test stack. Caveat: this is one laptop running everything, so the numbers show shape and first bottleneck, not a production capacity.

| ID | Target | Measured | Result |
|---|---|---|---|
| N1 writes at 25 req/s, 5 min (not the full 30 min) | p95 < 300 ms, p99 < 800 ms | p95 45 ms, p99 66 ms; 0 errors in 8,371 requests (all types) | met |
| N2 reads at 25 req/s, 5 min | p95 < 500 ms | p50 64 ms, p95 94 ms | met |
| N3 stress | ≥ 250 req/s, p95 < 1 s, < 1% errors | stopped itself at 22 s, when the ramp had reached about 50 req/s; throughput had flattened near 40 req/s. 1.0% errors (9 of 893, cumulative), p95 0.76 s. The first check runs at 20 s, so the exact breaking point is approximate | **not met**: the limit is roughly 40–50 req/s on this machine |
| N4 spike (25 → 125 req/s for 2 min, one site only) | p95 < 1 s | p95 9.3 s, 3.2% errors, 10,380 iterations dropped | **not met**; "no errors from other sites" and the 1-hour length were not tested |

Planned peak is 25 req/s, so the system has headroom of roughly 1.6× on this machine, not the 10× that N3 asks for.

**Where it breaks first: PostgreSQL CPU, not the API.** During stress and spike the database container used 500–1,060% CPU (of 1,000%) while the API stayed near 120%. The heavy query is the board's open-arrivals list (`src/Modules/Triage/Internal/OpenArrivals.cs`). It starts from `registration.arrival`, left-joins `triage.arrival_state`, and keeps rows where the state is not `closed`. No index can serve that condition, so each board read scans all of a site's history: `EXPLAIN ANALYZE` showed parallel sequential scans of `arrival` (about 36,000 rows for the site, out of 69,000) and `arrival_state` (about 139,000 rows), 28–48 ms of database time per read at 120 days of data. Cost grows with history, not with open patients. This is not a one-line index fix: it needs the query rewritten to start from the partial index `IX_arrival_state_site_id_next_retriage_due_at` (open rows only) or a site-scoped open-arrivals table. Changed on 24 Dec 2026: the board now reads the open states and `triage.arrival_without_state` (arrivals nobody has triaged yet, kept by triggers), both by index. The numbers in this table are from before that change. Second caveat: the load script never closes the arrivals it creates, so the open board grew by about 1,100 rows during a run; stress and spike were re-run after closing the earlier test rows.

### 24 Dec 2026: before and after the board change

Same machine and method as above, local only. Data: 120 days × 7 sites of demo data, 134,989 arrivals, 134,579 triages, 354 MB, 65 open patients. "Before" is commit `e735c94`, "after" is the board that reads open patients by index (ADR 0018, change of 24 Dec 2026), on the same database, minutes apart. No other test ran. Load average of the Mac (10 cores) just before: 5.8.

**N6, volume.** One request at a time, 30 per screen after 2 warm-up requests, so this is the time of the query, not of a queue.

| Screen | Before, p95 | After, p95 | Target | Result |
|---|---|---|---|---|
| Board | 114 ms | 14 ms | < 500 ms | met |
| Attention banner | 106 ms | 8 ms | < 2 s | met |
| Re-triage list | 4 ms | 6 ms | < 2 s | met |
| Seven-site overview | 633 ms | 682 ms | < 2 s | met; not touched by the change |
| Triagers overview | 671 ms | 669 ms | < 2 s | met; not touched by the change |
| Ops summary | 59 ms | 35 ms | < 2 s | met |

This is 120 days, **not the 2 years** N6 asks for: the target is met only at this size. Both overviews read the history and will grow with it. The board does not. Two years need about 7 GB of disk, which this Mac did not have free.

**N3 and N4, stress and spike.**

| ID | Before | After | Result |
|---|---|---|---|
| N3 stress (ramp to 600 per second, stops at p95 1 s or 1% errors) | stopped at 22 s: p95 2.2 s, 2.9% errors, 36 requests/s served | stopped at 94 s: p95 1.07 s, **0 errors** in 8,333 requests, 89 requests/s served on average; the ramp stood at about 140 per second | better, still **not met** (target 250 per second) |
| N4 spike (25 → 125 per second for 2 min, one site) | not run again; 11 Dec: p95 9.3 s, 3.2% errors | p95 6.1 s, 0 errors in 16,459 requests, 4,839 iterations not started | **not met** |

Read these with two limits. Everything runs on one laptop, k6 too, and the load average reached 48 in the spike. And the profiles never close a patient: a stress run leaves about 900 open patients on one board and a spike more, so each board answer gets longer during the run. No hospital's board does that. What the numbers do show: the server slows down and no longer refuses.

**N15 and N16, crash under load.** 25 requests/s for 2 minutes, stopped after 45 s. The script starts the container again at once, so this is start-up time and not the time to notice a fault.

| ID | Ready again | Failed requests | Confirmed records missing | Load average | Result |
|---|---|---|---|---|---|
| N15 API killed | 1.2 s | 20 of 3,382, within about 1 s | 0 of 376 arrivals, 0 of 376 triages | 2 | met (< 30 s, 0 lost) |
| N16 database stopped without warning | 0.7 s | 12 of 3,339, within 1 s | 0 of 334 arrivals, 0 of 334 triages | 7 | met; nobody had to act |

Timeline and actions: `docs/incidents/2026-12-24-database-restart.md`.

**N5, soak: 40 minutes on 24 Dec** (25 iterations/s, about 170 open patients, load average 2.7): 67,101 requests, none failed, p95 the same in the first and last 10 minutes (reads 12 ms, writes 49 and 48 ms). API memory grew 3% (276 → 284 MB), the database's 24% (198 → 246 MB, most of it early). The two 2-hour runs of 25 Dec are below: the first did not meet N5, the second did.

**The board's time follows the open patients, not the history.** With about 380 more open patients on one board (left over from the crash test) the same single request took 43 ms at p95 instead of 14 ms.

### 25 Dec 2026, night: the first 2-hour soak (N5)

The later run of the same day met N5; see the next section.

00:09 to 02:09 IST, commit `233bea1`, same machine and data as on 24 Dec, 25 iterations/s, `close.sh` running. **201,052 requests, 0 failed, 302 iterations not started.** N5 is **not met as measured**: a jam near the end spoiled the p95, and the API's memory grew more than 10%.

| N5 asks for | Measured | Result |
|---|---|---|
| p95 stable | reads 14 → 1,095 ms, writes 52 → 891 ms (first against last 15 minutes); medians 10.3 → 10.9 and 42 → 44 ms | **not met**; most likely the test machine, see below |
| No connection leak | the app's connections rose from 3 to 21 four times and fell back to 3 after the first three; the run ended 7 minutes after the fourth, still at 20 | met, except that the last fall was not seen |
| Memory growth under 10%, API | 171 → 203 MB, **+19%** (median of the first and last 15 minutes) | **not met**; no steady growth of the live heap in a later test of 14 minutes, see below |
| Memory growth under 10%, database | 318 → 326 MB, +3%, compared only at 9 or fewer connections (app and jobs). All samples: 321 → 351 MB, +10%. It ended at 540 MB, after the nightly refresh and with 36 connections | **not shown**; the short run below saw it fall again |

**The two jams most likely came from the Mac, not from the app.** Saved triages carry the time the load tool sent them, so the database shows the delay of each one. The slowest answers k6 saw were 7.5 s for a write and 9.9 s for a read, both in the second jam's quarter of an hour.

| Time | Delay from send to save | What else ran |
|---|---|---|
| 01:47 to 01:49 | up to 4.2 s | three rounds of browser and unit tests of other work, 01:46:58 to 01:49:48; load average up to 53 |
| 02:02 to 02:03 | up to 6.8 s | browser tests and a production build of other work, started at 02:01:49 and 02:02:16; load average up to 92 |
| 02:04:24 to 02:04:34 | at most 6 ms | the app's own nightly refresh of the reporting copy, 165,932 rows, 100 MB |
| All other times | p95 6 ms | the soak, and now and then lighter work |

The other work had not taken the lock that keeps heavy runs apart. Outside the two jams the slowest minute was 01:05, with a p95 of 74 ms.

**Short run to check this, 03:08 to 03:28,** commit `a62431e`, 20 minutes, with the nightly refresh started in the middle. The Mac was not quiet (load average about 8.5, up to 19.5), so its times compare only with themselves.
- 33,646 requests, 0 failed. p95 first against last 5 minutes: reads 46 → 44 ms, writes 137 → 120 ms, stable.
- During the refresh (23 s, 168,647 rows) the slowest save waited 102 ms.
- The refresh lifts the database's memory from 388 to 459 MB. About 5 minutes later, when its connections close, it is back at 372 MB.
- **Live heap of the API after a forced full collection: 20.8, 23.5 and 22.2 MB** after 6, 15 and 20 minutes, while the container stood at 175 to 188 MB. No steady growth in that time. 14 minutes are too short to rule out a slow leak, so a clean 2-hour run with heap readings was still open. The run in the next section has .NET's own heap counters all the time and one heap reading at the end.

**N16 again, with the 503 answer.** Database stopped without warning at 25 requests/s: serving again after 0.9 s; 20 of 3,377 requests failed within 1 s, **all with 503, none with 500**; 371 of 371 confirmed arrivals and triages in the database. Then the database was stopped for two minutes: the alert (runbook § 1) came 61 s after the stop and the all-clear 15 s after the start, both to a local test receiver.

### 25 Dec 2026, midday: the clean 2-hour soak (N5 met)

12:34 to 14:34 IST, commit `c64ecfa6`, same machine, 25 iterations/s, `close.sh` running. Fresh database with 134,989 arrivals loaded, then a freshly started API. No other test or build of this project ran. **201,490 requests, 0 failed, 42 iterations not started** (302 in the first run; the profile allows fewer than 100). N5 is **met in this run**. The memory result is close to its limit.

| N5 asks for | Measured (first against last 15 minutes) | Result |
|---|---|---|
| p95 stable | reads 16 → 15 ms, writes 58 → 55 ms; slowest single answers 2.7 s and 2.3 s | met |
| No connection leak | app and jobs together rose and fell several times; the highest was 41, between 13:23 and 13:33, and it was 6 again at 13:39. The last rise, to 27 at 14:28, was back at 6 at the end | met |
| Memory growth under 10%, API | 189 → 205 MB, **+9%** (means; by medians, as in the first run, 193 → 206 MB, +7%) | met, but close |
| Memory growth under 10%, database | 263 → 243 MB, −8%; highest 15-minute mean 304 MB | met |

**What grew in the API.** The first 15 minutes contain the start-up: the first sample is 94 MB. This explains a part of the +9%. Without those 15 minutes the growth is 197 → 206 MB, +5% (means of 30 samples at each end).

| Part of the API's memory | First → last 15 minutes |
|---|---|
| Private memory of the process | 108 → 123 MB, +14%; it reached 124 MB after one hour and then stayed between 120 and 123 MB (15-minute means) |
| File memory | flat, 90 MB |
| .NET heap, long-lived objects (gen 2) | flat, about 24 MB |
| .NET heap, large objects | flat, about 10 MB |
| .NET memory committed | 63 → 58 MB |

The flat heap counters show no sign of a leak in .NET objects in these two hours. One forced full collection after the run left 22.5 MB of live objects, in the range of the short run in the night (20.8 to 23.5 MB). The growth is outside the .NET heap, and its cause is not known.

**Limits.**
- One run on one laptop, with the load tool on the same machine. Two hours do not rule out a slow leak that needs days.
- The nightly refresh of the reporting copy did not run in these two hours. It lifted the database's memory in both runs of the night.
- The Mac's load average was 4.6 (mean), with one peak of 27.6 at 13:02 while macOS storage and indexing services were busy.

## To confirm with the clinical team
Real arrivals/day and peak hour per site; re-triage interval per zone; retention period for records and audit; device counts; whether the TV is smart.
