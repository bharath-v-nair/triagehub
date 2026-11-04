# Beyond triage: clinician ideas parked for the project lead

ADR 0020 keeps TriageHub to triage. These ideas came from a Kerala ED doctor ("S") during grilling (4–5 Nov 2026). They are **not planned**; show them to the project lead as "possible if you want it". Each would need its own ADR and more screens or a bigger mandate than the grant gives.

| Idea | What she said | Why parked |
|---|---|---|
| Doctor's note | Headings: chief complaint / HPI, past history, physical examination (per-system quick phrases), provisional diagnosis, investigations, management plan | No doctor screens at the bedside; paper case sheet is the legal record |
| Nursing note | "Seen by Dr X, advised …; given at 10:40" | Same; needs typing on a shared tablet |
| Doctor → nurse instructions | One-way: doctor advises, nurse does it and reports; a new instruction is a new entry | Verbal at the bedside today; double documentation |
| ED medicines | Medicine, dose, route, when + remarks; verbal at the bedside, recorded afterwards | Medication record = clinical system (ADR 0017 §6) |
| Discharge prescriptions | Wanted in ("papers out") | Pharmacy runs on eHealth; a TriageHub prescription doesn't reach it |
| Corrections | Strike-through kept visible, who and when; Dr B may correct Dr A; outside doctors read-only | Applies only if notes exist |
| MLC details + body diagram | Brought by, relation, phone; incident history; front/back/side outline, MLC only; written description always required; police intimation text-only | MLC register stays on paper; r22 report (`internal research notes…`) arrived 5 Nov, **not spot-checked** |
| Notes to eHealth by UHID | Other departments see ED notes | The visit summary to eHealth (ADR 0017) already carries the triage record |

Grilling record (kept for context):

## Round 1 (4 Nov 2026)
1. **Scope:** he asked for the best product, not demo-driven. Recommended: notes and doctor → nurse tasks are one loop (S's nursing note is "Dr X advised Y, I did Y at 10:40"), so both are in, built in order. Awaiting his yes.
2. **Doctor's first note headings (S):** chief complaint / history of present illness, past history, physical examination, provisional diagnosis, investigations, management plan. Physical examination: sections so doctors don't type everything (her sentence was cut off; existing design = RS, CVS, CNS, P/A, local, one-tap NAD).
   - **MLC (S):** only when tagged MLC, the doctor records extra: brought by, relation, phone of the person who brought them (asked of bystanders / patient), incident history (e.g. a/h/o RTA, two-wheeler vs four-wheeler, patient was rider). Formats differ by hospital, mostly paper. She shared a private Nagpur nursing home's police-intimation form as an example. Kerala format research: prompt `internal research notes` → `internal research notes…`.
3. **Who reads notes (S):** all ED doctors and nurses at the site: yes. Plus: other departments (e.g. OP) should see the ED information by the patient's unique ID. Already designed: ADR 0017 sends a visit summary to eHealth by UHID after disposition (fake adapter); the question is what goes in it.
4. **Corrections (S):** no delete; strike-through stays visible with the correction, time and who corrected. Dr A may revise own note; Dr B may strike Dr A's and revise, shown with Dr B's ID. Doctors outside the ED: read-only for ED notes, may add their own note below, never strike ED notes (role-based).
5. **Tasks (S):** NPO = nil per oral. Add more tasks as sensible. Nursing note pattern: "Patient seen by Dr X, advised ABCD injections; ABCD given at <time>." Flow: nurse vitals → doctor note + instructions → nurse does them, ticks off and writes notes from the triage tablet screen; doctor can give new instructions after reading. Handshake 1–2 steps max. Everyone sees everything; only the author side edits. Tablet: fast typing, keyboard must not hide the form, works offline.
   - **Conflict to resolve:** her example includes medicines ("advised ABCD injections"), but ADR 0017 §6 keeps orders out of scope (verbal + read-back, nurse's treatment entry).
6. **Board click (S):** pop-up quick look + "Open full record" page. Decided.
7. **MLC body diagram (him, from S):** MLC needs a compulsory full-body examination; paper forms have a body outline (front and side views) where injuries are marked. Wanted: an interactive version (doctor hovers / clicks a spot instead of drawing on paper). He can get references. Research added to r22 (Kerala formats, views, per-injury fields, open-source body SVGs / components).

## Round 2 (5 Nov 2026)
- **Body diagram (S):** lives in the doctor's *local examination*; front / back / side outlines (an NABH-format MLC register sold in India has front, back, side and head views). Click a spot → injury description (size, active bleeding, etc.). Used **only for MLC** (evidence if the case goes further); the **written description is always required** ("2×2×2 cm laceration, left wrist, lateral aspect"), and the police intimation carries text only, never the diagram. Little printing: hospitals use pre-printed paper.
- **eHealth summary (him):** yes: send doctor notes, nurse notes and the injury list in the visit summary.
- **Medicines (him + S):** ED medicines in the app: yes, four boxes (medicine, dose, route, when) **plus remarks** (doctor and nurse). At the bedside it stays **verbal** per protocol; the app is the **record afterwards**. He wants **discharge prescriptions in** ("papers out, digitised in"); this reverses ADR 0017 §6: parked, to grill.
- **Scope (him):** one-way only: doctor writes note / advice → nurse does it → nurse writes report → everyone reads. A repeat or new instruction = a new entry. No back-and-forth.
- **BLOCKER (him + S):** in Red / Yellow the doctor goes to the patient and tells whichever nurse is there; they don't sit at a PC. Fleet per Annexure IV: 28 tablets (4 per site), 11 doctor workstations (1–2 per site), 7 desk PCs (1 per site, data entry operator). Green: patient comes to the doctor. Private hospitals: doctors type at shared PCs later, or data entry operators do. Rest of round 2 (task recipient, nurse taps, visiting doctors, cross-role correction, exam phrases, police) waits on this.

## Step back (5 Nov 2026): what the grant pays for
He asked to stop and check what the funds are for before designing more. Source: Annexure IV (budget justification only; no protocol exists in what he has). Facts:
- Title: "a Digital Emergency **Triage** Management System to enhance patient safety and operational efficiency".
- Tablets: "ED point-of-care **triage** device, 24×7; 3–4 per ED". Workstations: "medical-grade AIO **triage** workstation", "patient-proximity clinical workstation". UPS "for triage workstation"; cart / wall-mount "for triage tablet + workstation". 43" display: "zone queue / token board". Token printer: "at triage entry".
- 3 data entry operators, 12-hour rotating duty, **lead site first**, "data capture"; "ground-level data entry" judged the bigger need.
Inference (not in the document): hardware sized for triage + re-triage + board, not for full case-sheet documentation in every area. 4 tablets ≈ triage desk + one per area (G.O. 998 re-triage "in each area"). 1–2 workstations suit glance-and-tap actions (seen, zone confirm, disposition), not long notes by 6 doctors.
Proposed: re-anchor ADR 0020 on triage scope; small items only (board pop-up; short nurse note; "doctor seen" from the area tablet, since `first_doctor_at` drives time-to-doctor); full notes, medicines, body diagram, discharge prescriptions, note sharing → a Phase 2 proposal for the PI. Awaiting his yes.
- **Visual explainer (5 Nov):** `private/ed-floor-explainer.html` (artifact, private): animated ED floor with only the funded devices; toggles quiet/busy, triage taps vs full notes, tablet plan A (1 triage + 3 areas) vs B (2 triage + Red + Yellow). Shows: busy hour saturates one triage tablet (example 25 × 2.5 min); full notes jam Screen 1; ₹2.5 L = IEC 60601-1 safety, IP65 wipe-clean, fanless, glove touch, mounting (r17), "patient-proximity" placement.

## Round 3 (5 Nov 2026): fitting triage scope to the floor (proposed, awaiting his yes)
- Grant fact: "Multi-site stepped-wedge cluster-randomised trial across 7 GMC EDs" (Annexure IV, last page). Product = evidence; timestamps must be right.
- Area tablet belongs to an area, not a nurse; any nurse signs in (PIN, ADR 0009). Default "my area" view with a switch to other areas / all; never locked.
- "Doctor seen" recordable by the area nurse **for a named doctor** (pick list) with the time it happened (`performedAt` already in the API), as well as by the doctor on a screen. Not recorded → stays "not seen" on the board (fail safe).
- Each screen gets an area setting at enrolment: all areas (1-screen sites) or Red + Yellow / Green; `GET /board?zone=` already exists.
- Red: doctor continuously at bedside, nurse records. Yellow: rounds, nurse records. Green: doctor at a desk, can tap himself.
- Doctors don't type full notes on the screen; paper case sheet stays. Out of ADR 0020 → Phase 2 proposal: full notes, ED medicines, body diagram, discharge prescriptions, task lists, eHealth note sharing.
- No redo of built work or mockups; ~1 PR of additions.
- Estimates (40 s taps, 5 min notes) are mine, unmeasured; even 3× taps still fits one screen.
