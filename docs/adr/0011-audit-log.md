---
status: accepted
date: 2026-10-25
---

# 0011 Audit log: append-only, same transaction, hash-chained

## Context
A clinical trial system must show who did what, when, and what the value was before: for the ethics committee, data queries, safety review and the VAPT audit. Central roles can read across sites (ADR 0006), so reads of patient data must be logged too.

## Decision
- **An `audit` schema with one append-only table**, monthly partitions. The API role has `INSERT` and `SELECT` only; no `UPDATE`/`DELETE` grants for anyone but a break-glass owner.
- **Change audit in the same transaction** as the change, via an EF Core `SaveChanges` interceptor: actor, role, site, device, time, entity, old and new values (identifying fields stored as references, not copied).
- **Access audit** (India EHR Standards 2016: every action including viewing) for: every patient-record open by anyone (list rows are not individual views), cross-site reads, exports and data freezes, sign-ins and PIN failures, device enrolment, role changes, rule publishing.
- **Tamper evidence:** each row stores a hash of its content plus the previous row's hash; a nightly job writes the day's final hash to the backup set and the ops view. A broken chain is an alert.
- **Search screen** (S10) for admin and clinical architect; every search is itself audited.
- Hashes are SHA-256. Retention: at least 1 year for security logs (DPDP Rule 6, from May 2027; CERT-In's 180 days is shorter) and at least 3 years after the study ends for trial records (ICMR 2017 §4.13); audit rows are never in the research reporting copy.

## Considered options
| Option | Why not |
|---|---|
| pgAudit only | Logs SQL statements, not business meaning (who changed the zone and why). Can be added for DBA-level auditing. |
| Event sourcing everything | Heavy for one engineer; triage is already append-only (ADR 0005). |
| Application logs / OpenTelemetry | Not durable, not tamper-evident, sampled. |

## Consequences
- Audit volume grows with every write; partitions keep queries fast and old months cheap to archive.
- The data query flow (correct a record at a site) shows old and new values straight from the audit.

## Defending it (likely drill-downs)
- *How do you stop an admin editing the audit?* No update/delete grants, plus the hash chain shows any change.
- *Why same transaction?* No audit gap if the app crashes between the change and the log.

## Revisions
- 25 Oct 2026: **ADR 0015** (Phase 0 review resolutions) overrides conflicting text here.
- 24 Dec 2026: **ADR 0038** builds the hash chain as its own table, linked after the write; the log rows hold no previous hash.
