---
status: accepted
date: 2026-10-25
---

# 0012 eHealth Kerala and ABDM: one adapter, a fake now, FHIR R4 shapes at the edge

## Context
Patients have a UHID from eHealth Kerala, which has APIs but no public specification. National exchange (ABDM) uses FHIR R4 with the NRCeS implementation guide (v6.5; v7 in preview). TriageHub is a separate system and must never stop registering patients because an outside system is slow or down.

## Decision
- **One interface, `IPatientDirectory`** (look up by UHID, search by name/phone/age), in the Integration module. **A fake implementation** backed by a synthetic directory now; the real eHealth client later behind the same interface.
- **Registration never waits on it:** lookup has a short timeout (2 s) and a circuit breaker (Microsoft.Extensions.Http.Resilience, built on Polly); on failure the arrival is registered without UHID and a "link UHID" task is queued.
- **FHIR R4 at the edge only:** an export endpoint returns arrivals as FHIR resources (Patient, Encounter, Observation for vitals, a triage-category Observation) shaped to NRCeS IG 6.5. Inside, the domain model stays our own.
- **Hand-mapped DTOs** for the few resources we use; the Firely .NET SDK is evaluated in Phase 2 after checking its licence.
- Contract tests pin the adapter's behaviour so the real client can be swapped in safely.

## Considered options
| Option | Why not |
|---|---|
| FHIR as the internal model | Verbose, slow to query, and couples the domain to an external standard. |
| Direct calls to eHealth from screens | Couples the UI to an unknown API; no fallback when it is down. |
| Embed TriageHub inside eHealth Kerala | Not possible: no access, different stack (Java), and the trial needs its own control. |

## Defending it (likely drill-downs)
- *What if eHealth is down?* Register without UHID, link later; triage is never blocked.
- *Why FHIR only at the edge?* Interoperability where it matters, a clean domain model inside.

## Revisions
- 26 Oct 2026: **ADR 0017** adds a second adapter interface in Phase 1, `IEhealthVisitSummary` (fake): after a disposition TriageHub sends a FHIR-shaped visit summary (Encounter, Observations, Condition) to eHealth. `IPatientDirectory` stays the only lookup; TriageHub never issues UHIDs or reads the hospital record.
