---
status: accepted
date: 2026-11-05
---

# 0020 Triage scope, care areas, and "doctor seen" from the area tablet

## Context
Clinical feedback (F22–F26) asked for free-text doctor and nurse notes, a doctor → nurse instruction loop, medicines, an MLC body diagram and discharge prescriptions. Grilling with him and a Kerala ED doctor (5 Nov 2026, notes in `docs/beyond-triage.md`) found that this does not fit the project:
- **Hardware is sized for triage.** Per college: 3–4 rugged tablets ("ED point-of-care triage device"), 1–2 medical touch workstations ("triage workstation", "patient-proximity"; 11 for 7 colleges), 1 desk PC + token printer, 1 token display.
- **The project is a trial.** The budget describes a "multi-site stepped-wedge cluster-randomised trial across 7 GMC EDs". The product is evidence about triage safety and flow; every timestamp counts.
- **How the floor works.** In Red and Yellow, doctors move between beds and instruct aloud; there are several doctors per zone and one area tablet. Nobody sits at a screen to write notes; the paper case sheet stays the legal record.
A worked example (busy hour ≈ 25 arrivals; estimates, not measurements) is in `private/ed-floor-explainer.html`: quick taps use a screen a few minutes an hour; full notes fill it; one triage tablet saturates at peak.

## Decision
1. **TriageHub stays a triage system.** ADR 0017 §6 stands. Free-text clinical notes, medicine records, doctor → nurse instructions, the MLC register and body diagram, police intimation and discharge prescriptions are out of scope. They are listed, with what the clinician said, in `docs/beyond-triage.md` for the project lead to decide on; nothing is built for them. Plan row 3b (ED notes and the nurse ↔ doctor loop) is replaced by U6 below.
2. **Care area.** The physical part of the ED where a zone's patients are cared for (triage desk, Red area, Yellow area, Green area). Every tablet and workstation has a care-area setting, chosen at enrolment and changeable by a site admin: a tablet has one (triage desk, Red, Yellow, Green); a workstation has one or more, or "all" (one-workstation sites). Lists and the board open filtered to the device's care area; one tap shows all; nobody is locked to an area. **Fail safe:** whatever the filter, every device shows a banner for any Red arrival and any critical re-triage elsewhere ("2 need attention in other areas"), and the filter resets to the device's care area at each sign-in.
3. **"Doctor seen" from the area tablet.** A nurse may record first doctor contact **for a named doctor** (picked from the site's doctors on shift) with the time it happened (`performedAt`: default now, never in the future, at most 60 minutes back). The record keeps who entered it and when. That doctor becomes the responsible doctor. The doctor, or a nurse with a reason, may correct the doctor or the time by an amendment (append-only). If nobody records it, the arrival stays "not seen" on the board (more urgent, never less) until a doctor contact or a disposition.
4. **Board quick look (F22).** Selecting a board card opens a pop-up: zone, waits, latest vitals and findings, re-triage due, flags (pregnant, allergy, possible MLC, unknown patient), responsible doctor; with "Open full record" to the full patient view (ADR 0017 §4, unchanged).
5. **Re-triage remark.** A re-triage may carry an optional short remark (≤ 280 characters, plain text, drives no rule), shown in the re-triage timeline. This is the only free text added.
6. **Build:** step **U6**, split: **U6a** API (care-area setting on devices, seen-on-behalf with amendment, re-triage remark, cross-area attention count) can run beside the UI steps; **U6b** tablet and board UI after U4.

## Considered options
| Option | Why not |
|---|---|
| Notes + instruction loop (r21 proposal) | Needs doctors at screens the sites don't have; double work with the paper case sheet; makes TriageHub a clinical record, which eHealth and paper own. |
| Nurse records verbal advice, doctor countersigns later | Still clinical documentation; same scope objection. Kept in `beyond-triage.md`. |
| Lock each tablet to one area | Nurses move between areas; a locked tablet hides patients when staffing changes. |
| "Seen" only by the doctor at a workstation | Doctors in Red and Yellow aren't at a screen; door-to-doctor time, a likely trial outcome, would be late or missing. |

## Consequences
- Door-to-doctor time can be recorded at the bedside; `performedAt` vs recorded time is kept so the analysis can measure entry lag.
- Fewer screens, less to build: one ADR, about 2 PRs, no redo of built work or mockups.
- New hazards H26–H28 (hazard log).
- If the project lead wants clinical notes later, a new ADR starts from `docs/beyond-triage.md`.

## Defending it (likely drill-downs)
- *Why not build what the doctor asked for?* We checked it against the grant, the hardware and how the floor works. Kept what serves triage and the trial; took the rest to the project lead as a proposal.
- *Isn't a nurse entering "seen" for a doctor unreliable?* It's attributed, time-bounded and correctable, and missing entries err towards "not seen". The trial data keeps both times.
