# Testing strategy

25 Oct 2026. Detail for ADR 0014. Every NFR in `docs/nfr.md` maps to a test below.

## Principles
1. **Clinical correctness first.** The suggested zone is safety logic; its tests are written before its code and reviewed by a clinician when one is available.
2. **Real dependencies.** PostgreSQL in containers (Testcontainers), real browsers (Playwright). No in-memory database.
3. **Tests are the definition of done** for every build step in `build plan (not published)`; AI agents may not merge without them.
4. **Evidence is published:** results feed the "Quality & performance" page on the demo.

## Layers
| Layer | Tool | What | Runs |
|---|---|---|---|
| Golden clinical cases | xUnit + Vitest/Jest, shared JSON | G.O. 998/2020 inputs → expected zone, per rule version, in both evaluators (ADR 0007) | every PR |
| Unit | xUnit, Vitest | rules, timers (due / overdue), calculations, mapping; table-driven | every PR |
| Integration | xUnit + Testcontainers (PostgreSQL 18) + WebApplicationFactory | endpoints with real DB: RLS isolation, permissions, audit rows, outbox, idempotency, migrations | every PR |
| Architecture | NetArchTest (`tests/TriageHub.Architecture.Tests`) | module boundaries (ADR 0002): only `Contracts` and the module class are public; nobody outside a module uses its `Internal`; only the host registers modules; every `src/Modules/*` folder is registered; no MediatR/AutoMapper/MassTransit | every PR |
| API contract | OpenAPI diff + schema validation | responses match `docs/api/openapi-phase-1.yaml`; breaking changes fail | every PR |
| Front-end components | Angular testing + Vitest | forms, lock screen, offline store | every PR |
| End-to-end | Playwright (projects: tablet, desk PC, workstation, display) | core journey per role; live update between two browsers; axe accessibility | every PR (smoke), nightly (full) |
| Offline / sync chaos | Playwright network control + API fault injection | 30 min offline, duplicate sends, out-of-order, conflicting edits, server restart mid-sync | nightly |
| Performance | k6 + ops view | average, peak, stress, spike, soak, volume, scalability (N1–N7) | on the Mac before each phase sign-off |
| Resilience | k6 + Docker commands | kill API, restart DB under load (N15–N16) | on the Mac, per phase |
| Security | OWASP ZAP baseline, `dotnet list package --vulnerable`, npm audit, Trivy (container), gitleaks | N20–N22 | every PR (scans), nightly (ZAP) |
| Privacy | log scanner, de-identification tests | N23–N24 | nightly |
| Page speed | Lighthouse CI | N9 | nightly until step 1.9, then every PR |
| Backup / restore | scripted drill | N17 | per phase, written up |
| AI evaluations | golden sets (ADR 0013) | accuracy, PII leaks, refusals | Phase 4, on demand |

## Non-technical tests (shown to the clinical team)
- **Clinical scenario run:** 30 scripted G.O. cases entered by a person; each must give the expected zone.
- **Time-to-triage drill:** timed registration and triage (N26).
- **Offline drill:** Wi-Fi off for 30 minutes mid-shift, then reconnect.
- **Peak-day simulation:** replay of a Sunday at 500 arrivals plus a Pooram-style surge.
- **Accessibility walk-through:** keyboard only, screen reader spot check, glare/colour-blind check on zone screens.

## Test data
- Unit and integration: small hand-written fixtures and builders.
- E2E and drills: the generator's seeded small dataset (ADR 0008).
- Performance: full dataset (2 years × 7 sites) plus replay mode.

## Rules for the build
- A bug fix starts with a failing test.
- Flaky tests are quarantined with an issue, never silently retried; fixed within the phase.
- Coverage is not a target, except: every rule branch and every API endpoint's permission check must have a test.
- CI pull-request pipeline under 10 minutes (N34); long suites run nightly.

## Quality & performance page
Latest k6 results (per profile, with date and machine), test counts by layer, Lighthouse scores, accessibility status, security scan summary, restore-drill times. Generated from CI artefacts, never typed by hand.
