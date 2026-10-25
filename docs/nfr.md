# Non-functional requirements

25 Oct 2026. Each requirement is a number with the test or monitor that proves it. "Prod" = KSDC production shape; "demo" = Mac / free link. Load figures assume **500 arrivals/day per site** (safe margin over the ~260/day estimate for TVM, `internal research notes`).

## Load model
| Input | Value | Source |
|---|---|---|
| Sites | 7 (scalability test to 28) | trial |
| Arrivals / day / site | 500 planning (Sunday +45%) | Kannur anchor scaled by OP volume, rounded up |
| Busiest hour | 2.5× the average hour, mornings | Kannur study, North India 09:00–12:00 |
| Requests per arrival | ~60 (registration, 1–4 triages, board/list reads, display, sync) | estimate; replaced by measured value after Phase 1 |
| **Planned peak** | **25 req/s** across all sites | 3,500/day × 2.5 ÷ 24 h × 60 ÷ 3,600 ≈ 6, ×4 safety for bursts |
| Devices | ~8 per site (~56) + ~10 central; ~300 staff accounts | estimate, ask in meeting |
| Data volume | 2 years × 7 sites ≈ 2.6 M arrivals, ~6 M triages | 3,500 × 730 |

## Requirements
| ID | Requirement | Target | Proven by |
|---|---|---|---|
| **Performance** | | | |
| N1 | Write API latency at peak | p95 < 300 ms, p99 < 800 ms | k6 peak profile (25 req/s, 30 min) on the Mac |
| N2 | Read API latency (board, lists) at peak | p95 < 500 ms | k6 peak profile |
| N3 | Stress | ≥ 250 req/s with p95 < 1 s and < 1% errors; breaking point and cause recorded | k6 stress profile, ramp until failure |
| N4 | Spike (Pooram-style: one site at 5× for 1 h) | no errors from other sites; p95 < 1 s | k6 spike profile |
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
| N17 | Backup | prod RPO 15 min (WAL archiving), RTO 1 h; demo RPO 24 h | restore drill, timed and written up |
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

## To confirm with the clinical team
Real arrivals/day and peak hour per site; re-triage interval per zone; retention period for records and audit; device counts; whether the TV is smart.
