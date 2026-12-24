---
status: accepted
date: 2026-10-25
---

# 0002 Back end: one .NET 10 modular monolith

## Context
Seven sites, a peak of about 25 requests/second (500 arrivals/day per site, see `docs/nfr.md`), one engineer, a yearly VAPT audit, and production on plain VMs at KSDC (Kerala State Data Centre). The domain has clear areas (registration, triage, rules, trial, research data) that must not tangle, but nothing needs to scale or deploy separately.

## Decision
- **One ASP.NET Core (.NET 10 LTS, supported to Nov 2028) process**, one deployable container, one database (ADR 0003).
- Split inside into **modules**, each its own project with a public contract and private internals: Identity & Devices, Registration, Triage, Rules, Board (live views), Trial, Research Data, Reporting, Audit, Integration (eHealth/FHIR adapter), Ops. Each module owns its own Postgres schema; no module reads another's tables.
- Modules talk through **in-process interfaces** for queries and **domain events written to an outbox table** for side effects (e.g. "triage confirmed" → board update, audit, reporting). Same transaction as the change, so an event is never lost or sent for a rolled-back change.
- **Minimal APIs** grouped per module; request handlers are plain classes, no mediator library.
- **EF Core 10 + Npgsql** for writes; hand-written SQL (Dapper or raw EF) allowed for heavy read queries and reports.
- **Architecture tests** in CI fail the build if one module references another's internals.
- **OpenTelemetry** for traces, metrics and logs from day one (feeds the live ops view, S7).
- Background work (outbox dispatch, nightly reporting copy, re-triage due checks) runs as hosted services in the same process.

## Considered options
| Option | Why not |
|---|---|
| Microservices | Distributed transactions, many deployables and network failure modes for one engineer and 25 req/s. Nothing needs independent scaling. |
| Plain layered monolith | Fastest to start, but modules tangle; harder to show boundaries in interviews and to extract later. |
| MediatR, AutoMapper, MassTransit | Not a cost problem: MediatR and AutoMapper (since July 2025) are dual-licensed with a free community licence for individuals and small companies; MassTransit v8 stays open source. The reason is simplicity: plain handler classes and hand-written (or Mapperly-generated) mapping are easy to read and debug, and a message broker is not needed at this scale. Free alternatives if ever needed: Mediator (source-generated, MIT), Mapperly (Apache-2.0), Wolverine (MIT). |
| Message broker (RabbitMQ, Azure Service Bus) | Adds infrastructure KSDC must run. A Postgres outbox gives reliable in-process events; extract to a broker if a module is ever split out. |

## Consequences
- One thing to deploy, monitor, patch and audit; one transaction covers a triage and its events.
- A module can later become a service: its schema and contract are already separate.
- Discipline is enforced by tests, not by network walls, so the architecture tests are mandatory.

## Defending it (likely drill-downs)
- *When would you split a module out?* When it needs a different scaling profile, release cadence or team (e.g. the Phase 4 AI features calling slow external APIs).
- *What does the outbox protect against?* The dual-write failures: "saved but event lost" and "event sent but save rolled back".
- *How do you stop modules leaking?* Separate projects, `internal` types, schema per module, architecture tests in CI.

## Revisions
- 25 Oct 2026, from R10 (`internal research notes`):
- Lucky Penny's community licence for MediatR/AutoMapper **excludes government and quasi-government entities and universities**, so a government hospital deployment would need a paid licence. This makes the no-mediator choice a requirement, not just a preference. MassTransit v8 (Apache-2.0) is supported only to 31 Dec 2026; v9 is commercial.
- Architecture tests use **NetArchTest** (MIT, v1.3.2 May 2026); ArchUnitNET is mid-migration to a new project.
- 25 Oct 2026: **ADR 0015** (Phase 0 review resolutions) overrides conflicting text here.
- 24 Dec 2026: **ADR 0039** lets the Reporting module read other modules' tables with SQL, select only.
