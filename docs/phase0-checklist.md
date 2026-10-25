# Phase 0 checklist (full depth) and chat plan

Written 25 Oct 2026. Each chat ticks its rows, updates the playbook stamp (row in brackets) and records weekly % before/after in `HANDOFF.md`.

## Files (≈ 30)
| # | File | Playbook | Chat |
|---|---|---|---|
| 1 | `CONTEXT.md` glossary (G.O. 998/2020 and trial terms) | A2 | 1, grows in every chat |
| 2 | `docs/adr/0001-front-end.md` Angular 22 + spartan/ui + AG Grid Community + ECharts | A3 | 1 |
| 3 | `docs/adr/0002-back-end-shape.md` .NET 10 modular monolith | A3 | 1 |
| 4 | `docs/adr/0003-database.md` PostgreSQL 18 | A3 | 1 |
| 5 | `docs/adr/0004-hosting.md` Mac for demo + load tests, Render + Neon + Cloudflare Pages on demand, KSDC shape for production, Azure IaC (not run) | A3 | 1 |
| 6 | `docs/adr/0005-offline-sync.md` IndexedDB + outbox, append-only triage events | A3 | 2 |
| 7 | `docs/adr/0006-hospital-isolation.md` row-level security per hospital | A3 | 2 |
| 8 | `docs/adr/0007-rule-versioning.md` | A3 | 2 |
| 9 | `docs/adr/0008-synthetic-data.md` generator, sources, replay mode | A3 | 2 |
| 10 | `docs/adr/0009-auth-shared-devices.md` roles, PIN re-login, device registration, TV pairing | A3 | 2 |
| 11 | `docs/adr/0010-real-time-updates.md` SignalR vs polling | A3 | 2 |
| 12 | `docs/adr/0011-audit-log.md` | A3 | 3 |
| 13 | `docs/adr/0012-ehealth-fhir-adapter.md` | A3 | 3 |
| 14 | `docs/adr/0013-ai-boundaries-and-providers.md` | A3 | 3 |
| 15 | `docs/adr/0014-testing-strategy.md` (detail in `docs/testing-strategy.md`) | A3, B2 | 3 |
| 16 | `docs/brief.md` (replaces the old brief, archived in private notes) | A1 | 3 |
| 17 | `docs/nfr.md` non-functional requirements, each a number with a test | A4 | 3 |
| 18 | `docs/testing-strategy.md` | B2 | 3 |
| 19 | `docs/hld.md` C4 context, container, deployment views (all phases) | A5 | 4 |
| 20 | `docs/data-model.md` ERD for all phases, identifying columns flagged | A7 | 4 |
| 21 | `docs/design/design-brief.md` tokens, references, device layouts, chart rules | — | 4 |
| 22 | `docs/lld/phase-1.md` modules, sequence diagrams (register, triage, re-triage, disposition, offline sync) | A6 | 5 |
| 23 | `docs/api/openapi-phase-1.yaml` | A6 | 5 |
| 24 | `docs/security/threat-model.md` (STRIDE) | A8 | 5 |
| 25 | `docs/clinical-safety/hazard-log.md` (DCB0129-style) | A9 | 5 |
| 26 | `docs/data-protection.md` (DPIA, DPDP Act) | A10 | 5 |
| 27 | `docs/demo-plan.md` demo script, test evidence, load scenarios | — | 6 |
| 28 | `build plan (not published)` build steps for all phases; each phase starts with its own design step | A11 | 6 |
| 29 | `docs/review/phase0-signoff.md` by a separate Opus reviewer | A12 | 6 |
| 30 | Repo: `README.md`, `.gitignore` (private/), PR template, `.github/workflows/ci.yml`, private GitHub repo | B1, B4 | 6 |
Chat A (25 Oct) DONE: rows 1–28 (demo plan + build plan added); rows 1–26 (incl. LLD, OpenAPI, threat model, hazard log, data protection); before that rows 1–21 (glossary, ADRs 0001–0014, brief, NFRs, testing strategy, HLD, data model, design brief), cost ~2% weekly.
Already exists: `docs/users-and-screens.md`, `decision log (not published)`, `interview notes (not published)`.

## Chats
Not fixed. Work down the table in order; each chat continues until its context nears ~150k, then hands off. Likely shape: A = glossary + all 14 ADRs (record weekly % after ADR 0004 and at the end); B = brief, NFRs, testing strategy, HLD, data model, design brief; C = Phase 1 LLD, OpenAPI, threat model, hazard log, data protection; D = demo plan, build plan, reviewer sign-off, repo + CI. Estimate ~15–20% weekly in total; re-estimate after ADR 0004.
