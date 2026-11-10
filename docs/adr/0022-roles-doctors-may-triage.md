---
status: accepted
date: 2026-11-10
---

# 0022 Roles decide permissions; doctors may triage; devices decide nothing

Amends ADR 0017 (screens per role) and the role → screen map in `web/src/app/core/session/roles.ts`. ADR 0020 (care areas, "doctor seen" on behalf) stands.

## Context
At GMC Thiruvananthapuram on 10 Nov 2026 the ED team said:
- Doctors **often do triage** themselves (nurses are supposed to), and doctors use **tablets** too.
- Nurses would use the zone board as much as doctors.
- How many tablets and workstations each ED gets, and who uses which, is not decided.

The app tied screens to roles and, by habit, roles to devices: Nurse → triage tablet, Doctor → board on a workstation. The API already lets Nurse and Doctor record a triage (`TriageEndpoints.ClinicalRoles`) and keeps disposition, doctor assessment and MLC confirm/clear doctor-only. The UI routes (`ROUTE_ROLES`) do not: triage is Nurse-only, board and patient page are Doctor-only. A triage row stores the author as `NurseId` and does not store the author's role.

## Decision
1. **Roles decide permissions; the device kind decides nothing.** Any screen a role may use works on a tablet or a workstation. Device kind only sets layout defaults (ADR 0019) and the care-area filter (ADR 0020 §2).
2. **Triage and re-triage:** Nurse **or** Doctor. Every triage records **who** (staff id) and **in which role** (`Nurse` / `Doctor`). The field `NurseId` becomes a role-neutral author (preferred: `TriagedBy` + `TriagedByRole`, with a migration that keeps existing rows as role `Nurse`). Reports can then split triage by role, which the trial may want (who triages, and does it change times or accuracy).
3. **Doctor-only:** doctor assessment, provisional diagnosis, disposition (including died in ED and brought dead → Black), MLC confirm and MLC clear. The API enforces these (it already does; tests must prove it); the UI hides or shows them read-only for a Nurse ("Doctor records this").
4. **Nurse and Doctor both:** zone board, patient page, re-triage, raise possible MLC, "doctor seen" for a named doctor (ADR 0020 §3), the waiting list.
5. **Home after sign-in** stays by role (Doctor → board, Nurse → triage), but both have both screens one tap away. The DEO keeps registration only.
6. **Fail safe unchanged:** the role of the person triaging never changes the rule result or makes a zone less urgent; the rules' zone and the mismatch flag (ADR 0019 §5) apply to both roles.
7. **Glossary:** a Triage is by a nurse or a doctor ("triager" in prose; not a new code term).

## Consequences
- Step **R1** (roles change): `ROUTE_ROLES` (triage and board open to Nurse and Doctor), triage author + role (migration), API tests for each doctor-only action as a Nurse (403) and each shared action as both, e2e: a Doctor triages on a tablet-sized viewport; a Nurse opens the board and patient page and sees no disposition control.
- Board and patient page sessions (10 Nov) already gate doctor-only controls by role in their own files.
- Labels: "Triage nurse" in the header stays for the Nurse role; screens say "Triaged by Dr X" or "Triaged by Nurse Y".

## Considered options
| Option | Why not |
|---|---|
| Keep triage Nurse-only | Contradicts what the ED does; doctors would triage on paper and the trial loses those timestamps. |
| Bind roles to devices (tablet = nurse, workstation = doctor) | Device counts per ED are not known; doctors use tablets; a lost or moved device would change who can do what. |
| One combined "Clinician" role | Loses the doctor-only safety boundary (disposition, death, MLC) the hazard log relies on. |
