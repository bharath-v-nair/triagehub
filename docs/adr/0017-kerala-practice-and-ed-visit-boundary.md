---
status: accepted
date: 2026-10-26
---

# 0017 Kerala practice alignment, the doctor's workspace, and the TriageHub / eHealth boundary

## Context
A Kerala doctor reviewed the Phase 1 mockups (feedback F1–F18 in `clinical review notes (not published)`). Research R16–R19 (`internal research notes`) checked her points against the G.O. 998/2020 text, Kerala DME orders and Indian hospital software (NextGen eHospital, C-DAC e-Sushrut, NIC e-Hospital). Findings that drive this ADR:
- The G.O. posts a triage-trained **staff nurse** who triages every patient and informs the doctor; the doctor on duty assesses, treats and decides admission, discharge or referral.
- Our non-Kerala parts were our own gap fills (glucose in mmol/L; temperature and pain optional).
- The S5 mockup gives the doctor only a board, a short side sheet (zone, complaint, triage list) and disposition. There is nowhere to see every triage finding, write an assessment, record treatment, or see earlier visits. In ED information systems (Epic ASAP, Oracle FirstNet, e-Sushrut emergency) triage, the tracking board and the ED doctor's documentation are one module; the hospital record (labs, imaging, prescriptions, discharge summaries) lives in the EMR (R16 §5, R18).
- eHealth Kerala owns identity: a statewide UHID (temporary "T…" at walk-in, permanent with Aadhaar). Only Thrissur publicly runs an eHealth casualty module; ED documentation elsewhere is unknown (R16).
- The ICMR project is itself named TriageHub (ICMR selected proposal 150), framed around patient safety and ED operational efficiency.

## Decision
**1. Boundary.** TriageHub owns **the ED visit**: arrival, triage, re-triage, the doctor's assessment and treatment in the ED, MLC flag, disposition. eHealth owns **who the patient is** and **their hospital record**. TriageHub never issues UHIDs and never copies or shows the hospital record; it links out ("Open in eHealth", by UHID) and sends a visit summary back (FHIR Encounter + Observations + Condition, through the ADR 0012 adapter; fake in this project). Everything crossing the boundary goes through the adapter, so a real eHealth API replaces the fake without touching modules.

**2. Registration (S2).** Name, age, sex required, or "Unknown patient" (estimated age, sex, identifying marks) for an unconscious or unidentified patient, linked to a real identity later (unknown→known, audited). Phone and address are asked every time; skipping needs a reason (no phone, unconscious, refused, not known). Brought by (name, relation) and brought dead stay. UHID: search eHealth by UHID / phone / name; found → prefill identity; not found → "UHID pending", never blocking care. Aadhaar is never asked for or required.

**3. Nurse triage form (S3).** Follows the G.O. wording and order; nothing is invented.
- Top: pregnancy block for women 12–50: pregnant yes / no / not sure; if yes, weeks of gestation, gravida and parity (optional).
- Vitals: RR, SpO2, pulse, BP, AVPU or GCS, **temperature (required; "could not measure" allowed for an unstable Red patient)**, pain score (optional, not in the G.O.), **GRBS in mg/dL (optional; prompted for altered sensorium, seizure or known diabetic; alert < 70 mg/dL; replaces the mmol/L gap fill of ADR 0007)**.
- Airway: the G.O. observation only ("Noisy breathing / stridor" vs "Patent airway"); no airway-assessment language. The doctor assesses and manages the airway.
- Disability: AVPU / GCS and suspected spine injury; **single breath count appears only when cervical-spine injury is ticked**, as in the G.O.
- Complaints in three groups, as in the G.O.: **Medical**, **Trauma** (mechanism of injury and burns inside it), **Patient factors**. Items are tapped (they drive the zone rules); tapped items show as chips at the top; a free-text "Other complaint" box drives no rule. Drug allergy stays where it is.
- Possible MLC: nurse or registration may raise it; the doctor confirms or clears it.

**4. Doctor's workspace (S5).** The board stays. Opening a patient opens a **full patient view** (not the side sheet), sized for the real workstation browser (1536×864 and 1280×720, R17), with:
- Header: name, age, sex, UHID or pending, zone, time waiting, flags (pregnant, allergy, possible MLC, unknown patient).
- **Triage**: every nurse finding and vital, and the re-triage timeline, read-only.
- **Assessment** (doctor): trauma → primary survey A, B, C, D, E; medical → RS, CVS, CNS, P/A, local examination; each a short text field with a one-tap "NAD" (no abnormality detected); provisional diagnosis (text).
- **Treatment in ED**: time-stamped entries (what was given or done, dose / route as text, time, by whom); append-only, corrected by an amendment with a reason.
- **Previous ED visits** (TriageHub's own data): date, zone, provisional diagnosis, treatment, disposition; plus "Open in eHealth". A new triage never pre-fills old vitals.
- **MLC**: confirm or clear (doctor only), with time.
- **Disposition** (Kerala words): admitted (ward / ICU), discharged, referred to higher centre, LAMA / DAMA, absconded, died in ED, brought dead, sent to OP / fast track. Doctor-signed, once, as before.
- Doctors may filter the board to "my zone"; no doctor grade is tied to a zone (the 2019 DME order requires supervision; no state rule maps grades to zones).

**5. Waiting-room display (S6).** The "waiting to see a nurse" panel is grey, never black (black means dead in Kerala EDs).

**6. Still out of scope:** orders and prescriptions, lab and imaging requests or results, the full case sheet beyond the fields above, discharge summaries, wound certificates and police intimation forms, Aadhaar / eKYC, a real eHealth connection.

## Consequences
- Clinical notes are now medico-legal records: append-only with amendments, signed with the per-shift signing key (ADR 0009), audited (ADR 0011), site-isolated (ADR 0006). New hazards: wrong-patient documentation, stale previous-visit data read as current, amendment hiding an original; add to the hazard log with controls.
- Docs to update in one spec step (plan step 1.1c): `docs/brief.md` (scope lines), `docs/users-and-screens.md` (S2, S3, S5), `docs/data-model.md` (patient identity fields, unknown→known link, pregnancy, temperature / GRBS, MLC flag, `doctor_assessment`, `treatment_entry`, disposition kinds), `docs/lld/phase-1.md` and `docs/api/openapi-phase-1.yaml` (new endpoints), `docs/adr/0007-rule-versioning.md` (GRBS replaces the mmol/L glucose gap fill; SBC conditional), `docs/clinical-safety/hazard-log.md`, `docs/design/design-brief.md` (workstation viewports), `CONTEXT.md` (MLC, GRBS, gravida / parity, LAMA / DAMA, absconded, unknown patient), golden cases touched by glucose.
- Plan: new step 1.1c (spec update, before 1.2b), new build step 1.6c (doctor assessment, treatment, previous visits, MLC API), step 1.9 grows (full patient view). Credit: about +$15 over the earlier plan; the overflow runs on the weekly plan after 4 Nov.
- Mockups are not redone. The 1.8 and 1.9 build steps implement S2, S3 and S5 from this ADR with the UI kit, and their reviewer checks them against it; screenshots go in the PR for approval.
- Validated publicly, not with a site: exact eHealth fields and APIs, the trial protocol's data items, and each GMC's casualty documentation stay open questions for the team.
