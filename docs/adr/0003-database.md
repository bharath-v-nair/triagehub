---
status: accepted
date: 2026-10-25
---

# 0003 Database: PostgreSQL 18

## Context
Data is relational (patients, arrivals, triages, sites, rule versions) and must be reported on, isolated per site, audited, and held at KSDC on our own VM. Running cost must be ₹0 for the demo and licence-free in production. Rule snapshots and Triage Format answers vary in shape.

## Decision
- **PostgreSQL 18** (supported to 2030) for the live database, the reporting copy and tests.
- **Row-level security** enforces site isolation inside the database, not only in code (detail in ADR 0006).
- **JSONB** for variable-shape data: the Triage Format answers and the rule-version snapshot each triage used; everything queried often stays in real columns.
- **UUIDv7 keys**: time-ordered, so inserts stay index-friendly, and offline devices can create IDs without asking the server (ADR 0005). Generated in .NET (`Guid.CreateVersion7()`), so any host's Postgres version works.
- **`timestamptz` everywhere**, stored in UTC, shown in IST.
- **One schema per module** (ADR 0002); EF Core migrations applied by a migration bundle in the deploy pipeline, never at app start-up.
- The **reporting copy** is a separate database with de-identified views, refreshed nightly; analyst tools only ever connect there, with a read-only role.
- Tests run against real PostgreSQL in containers (Testcontainers), never an in-memory fake.

## Considered options
| Option | Why not |
|---|---|
| SQL Server | Licence cost at KSDC; Express caps at 10 GB. Technically fine (it has row-level security too). |
| MySQL | No row-level security. |
| MongoDB | Data is relational and reporting-heavy; joins and constraints matter. |
| SQLite | No concurrent multi-site writes, no row-level security. |

Not a reason: "Kerala government uses PostgreSQL". eHealth Kerala's one directory record says so, but the choice stands on its own merits.

## Consequences
- Neon (hosted demo, ADR 0004) must run a compatible version; we use no PG 18-only feature in the schema, so 17 also works.
- Row-level security needs care with connection pooling: the site is set per transaction, never per connection (ADR 0006).
- Backups: nightly `pg_dump` plus a tested restore drill (RPO/RTO in `docs/nfr.md`). *Changed by ADR 0047 for our own servers: continuous, to any minute.*

## Defending it (likely drill-downs)
- *Why JSONB and not columns?* Only for parts whose shape changes with the rule version; queried fields are indexed columns.
- *Why UUIDv7 over an int identity?* Offline devices create records before the server sees them; v7 keeps B-tree inserts sequential, unlike random v4.
- *Why test against real Postgres?* Row-level security, JSONB operators and migrations behave differently in fakes.

## Revisions
- 25 Oct 2026: **ADR 0015** (Phase 0 review resolutions) overrides conflicting text here.
