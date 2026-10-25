---
status: accepted
date: 2026-10-25
---

# 0006 Site isolation: one database, PostgreSQL row-level security per site

## Context
Seven sites share one system. Staff at one site must never see another site's patients, even through a bug in a query. Central roles (PI, coordinator, clinical systems architect, biostatistician) need cross-site views. A yearly VAPT audit will probe for exactly this leak.

## Decision
- **One database, `site_id` on every site-scoped table, PostgreSQL row-level security (RLS) policies on all of them**, with `FORCE ROW LEVEL SECURITY` so even the table owner is filtered.
- The API connects as a **non-owner role**; migrations run as a separate owner role.
- For each request the API sets the scope with **`SET LOCAL app.site_id`** (and `app.scope = 'site' | 'all'`) inside the transaction, via an EF Core interceptor. `SET LOCAL` ends with the transaction, so a pooled connection never carries the last user's site (works with Npgsql pooling and PgBouncer/Neon transaction pooling).
- `app.scope = 'all'` is allowed only for central roles from the token claims; cross-site access by central roles is read-only for patient data and always audited.
- **Defence in depth:** EF Core global query filters on `site_id` as well, so a missing policy is caught twice.
- **CI isolation tests:** a test lists every table with a `site_id` column and fails if it has no policy; integration tests sign in as site A and assert zero rows from site B for every endpoint.
- The research reporting copy is de-identified and separate (ADR 0003); RLS there is by role, not site.

## Considered options
| Option | Why not |
|---|---|
| Database per site | Seven databases to migrate, back up and monitor; cross-site dashboards need federation. |
| Schema per site | Same migration fan-out, plus dynamic schema switching. |
| App-level filter only | One forgotten `Where` leaks data; auditors prefer enforcement in the database. |

## Consequences
- Every new table needs a policy; the CI test enforces it.
- Bulk jobs (reporting copy, data freezes) run as a dedicated role with explicit cross-site rights, logged.
- RLS adds a small per-query cost; measured in the volume test (`docs/nfr.md`).

## Defending it (likely drill-downs)
- *Doesn't connection pooling break RLS?* Only if the setting is per session; `SET LOCAL` is per transaction.
- *Owner bypasses RLS?* Yes by default; `FORCE ROW LEVEL SECURITY` plus a non-owner app role.
- *How do you prove isolation to the auditor?* Policy-coverage test plus cross-site integration tests in CI, and audit of every `all`-scope read.

## Revisions
- 25 Oct 2026, from R10 (`internal research notes`):
- On Neon, roles created in the Console/API get `neon_superuser` with **BYPASSRLS**; the app role is created with SQL so RLS applies. With Neon's PgBouncer transaction pooling, Npgsql uses `No Reset On Close=true` (or its own pooling off); `SET LOCAL` inside the explicit transaction stays correct. No session-level `SET`, no session advisory locks.
- 25 Oct 2026: **ADR 0015** (Phase 0 review resolutions) overrides conflicting text here.
- 26 Oct 2026, from step 1.2b (PR #6): "via an EF Core interceptor" means the request transaction sets the scope with `SET LOCAL` when it opens, and an EF Core interceptor refuses any command outside that transaction. Same guarantee (no query runs without a scope; the scope dies with the transaction); wording clarified, decision unchanged.
