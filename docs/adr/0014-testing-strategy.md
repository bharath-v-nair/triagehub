---
status: accepted
date: 2026-10-25
---

# 0014 Testing: real dependencies, clinical scenarios first, evidence published

## Context
A triage system is safety-relevant, and this one must prove quality to a hiring team who may only see a link. Tests must catch wrong zones, cross-site leaks, lost offline records and slow screens, and the results must be visible. Detail lives in `docs/testing-strategy.md`.

## Decision
- **Clinical scenarios first:** G.O. 998/2020 cases → expected zone, as golden cases run in both the .NET and Angular suites (ADR 0007).
- **Unit:** table-driven tests for rules, timers and calculations.
- **Integration:** real PostgreSQL via Testcontainers; no in-memory database. Includes row-level security isolation and permission tests for every endpoint (ADR 0006).
- **API contract:** tests against the OpenAPI document.
- **End-to-end:** Playwright at every device size (tablet, desk PC, workstation, display).
- **Offline and sync chaos:** duplicates, out-of-order, conflicts, 30-minute disconnect (ADR 0005).
- **Performance:** k6 profiles on the Mac: average, peak (25 req/s), stress (from 250 req/s to breaking point), spike (Pooram-style surge), soak (2 h), volume (2 years × 7 sites), scalability (7 → 14 → 28 sites), resilience (kill the API, restart the database under load).
- **Security:** OWASP ZAP baseline, dependency and container scans, secret scanning.
- **Accessibility:** axe checks, WCAG 2.2 AA. **Page speed:** Lighthouse CI.
- **Operations:** migration tests, backup/restore drill. **AI:** evaluation sets (ADR 0013).
- **Non-technical drills:** time-to-triage, offline drill, peak-day simulation.
- **Evidence:** CI runs everything except the long load and soak runs; results feed a "Quality & performance" page on the demo.

## Considered options
| Option | Why not |
|---|---|
| In-memory database for speed | Misses RLS, JSONB and migration behaviour. |
| Load-testing the free hosted tier | Measures Render's limits, not ours; breaks their terms. |

## Defending it (likely drill-downs)
- *What breaks first under stress, and why?* Recorded from the stress run, with the fix.
- *How do you test a clinical rule change?* Golden cases must pass before the version can be published.

## Revisions
- 25 Oct 2026, from R10 (`internal research notes`):
- **GitHub Free cannot enforce branch protection on a private repository** (needs Pro). Open decision for him: public repo (protection + free CI minutes) vs private repo with protection by convention. Recorded in HANDOFF until decided.
- Tools pinned: Testcontainers .NET 4.16 with `postgres:18`, NetArchTest, k6 2.3 (custom SignalR framing), Lighthouse CI, `zaproxy/action-baseline` (passive scan only, not a pen test).
