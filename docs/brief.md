# TriageHub brief

Version 2, 25 Oct 2026 (replaces `BRIEF.md`, kept for history). Terms as in `CONTEXT.md`.

## Problem
Since G.O.(Rt) 998/2020, every Kerala government ED must triage every patient on a paper Triage Format into Red / Yellow / Green / Black zones, give Green patients tokens, re-triage waiting patients periodically and send a monthly report to the DHS/DME. On paper, re-triage depends on someone remembering, waiting times are invisible, and the monthly report is compiled by hand. The ICMR TriageHub trial (seven GMCs, lead GMC Thiruvananthapuram) tests whether a digital triage system improves this, in a stepped-wedge design: sites switch from paper to TriageHub one group at a time.

## What TriageHub is
A portfolio product built to full scope (Phases 0–5), not the system ICMR will use. It shows the hiring team the system can be built, and is the author's main .NET + Angular project. All data is synthetic.

## Users
Twelve user types (`docs/users-and-screens.md`): DEO, triage nurse, ED doctor, hospital manager, waiting-room display, PI, project coordinator, clinical systems architect, biostatistician, data analyst, field coordinators, system admin. Outside recipients: DHS/DME, ICMR, ethics committee.

## Version 1 (Phase 1): the core journey, 8 screens
Sign-in (shared devices, ADR 0009) → registration with token → triage with suggested zone and override reason → re-triage list (due / overdue) → zone board and patient view with disposition → waiting-room display → live ops view → seven-site overview. Offline on the tablet, live updates, site isolation, audit, synthetic data with replay.

**Boundary with eHealth Kerala (ADR 0017).** TriageHub owns **the ED visit**: arrival, triage, re-triage, the doctor's assessment and treatment in the ED, the MLC flag and the disposition. eHealth owns **who the patient is** (UHID) and **their hospital record**. TriageHub never issues UHIDs and never copies or shows the hospital record: it links out ("Open in eHealth", by UHID) and sends a FHIR-shaped visit summary back through the eHealth adapter (ADR 0012; fake here). The patient view on the doctor's workstation (S5) is therefore a full ED patient view: every triage finding, the doctor's assessment and provisional diagnosis, treatment entries, previous ED visits, MLC confirm / clear and the Kerala disposition words (ADR 0017).

## Later phases
2 Trial and research (dashboards, trial control, rules workbench, safety review, data quality, research export, reports) · 3 Resilience (sync status and conflicts, backups, runbook, chaos) · 4 AI layer (non-clinical only, ADR 0013) · 5 Story (deck, video, shareable link package).

## Out of scope
- Any AI that suggests or changes a zone or treatment.
- Real patient data, real eHealth Kerala or ABDM connections (a fake adapter only; ADR 0017 keeps a real eHealth connection out of scope).
- Inferential statistics (the trial team uses R/Stata).
- Clinical orders, prescriptions, billing, bed management, lab/radiology (requests or results).
- The full case sheet beyond the ADR 0017 fields, discharge summaries, wound certificates, MLC registers and police intimation forms (ADR 0017).
- Showing or copying the hospital record from eHealth; issuing UHIDs; asking for Aadhaar or eKYC (ADR 0017).
- Native mobile apps (the PWA covers the tablet).
- Any paid hosting or service except capped, prepaid AI for the demo.

## Success measures (numbers; tests in `docs/nfr.md`)
- A Green triage is recorded within **60 s** of starting the form; registration within **30 s**.
- **100%** of G.O. 998/2020 golden cases get the right suggested zone.
- **No triage record lost or duplicated** after 30 minutes offline.
- Zone board updates within **2 s** of a triage being confirmed.
- Handles **25 req/s** (planned peak) with p95 < 300 ms on writes, and holds at **250 req/s** in the stress test.
- Zero data from another site visible to site staff (isolation tests pass for every endpoint).
- Running cost **₹0/month** (excluding capped AI demo credit).

## Constraints
Clinical basis G.O. 998/2020 · stack .NET 10 + Angular 22 + PostgreSQL 18 (ADRs 0001–0003) · production shape: KSDC VMs; demo on the Mac + free link (ADR 0004) · DPDP Act 2023 and CERT-In guidance · yearly VAPT · one engineer with AI coding agents.
