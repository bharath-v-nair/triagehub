---
status: accepted
date: 2026-12-09
---

# 0023 Lowering a zone: who may, with which reason, and how it is measured

Amends ADR 0007 (override reason as free text) and the triage rules in LLD §4.2. ADR 0019 §5 (nurse vs rules mismatch on the board) and ADR 0022 (doctors may triage) stand.

## Context
Since step U3 the triage form lets the triager choose another zone than the suggested zone. Any change, up or down, needs a reason picked from "Re-measured", "Known baseline", "Clinical judgement", "Other", and the reason and note are stored joined in one text column (`override_reason`). Three gaps follow:
- Under-triage of a Red patient is the worst error the system can allow (hazard H1), yet any nurse could move Red straight to Green.
- "Clinical judgement" with no note is the easy default, and a joined text column cannot be counted, so no report can show why zones are lowered.
- Raising a zone, the safe direction, costs the same as lowering it.

The trial also wants the lowering rate as a study measure (how often staff disagree downwards with the rules, and why).

## Decision
1. **Raising** a zone is one tap and needs no reason. **Lowering** needs a reason code.
2. **Only a Doctor may lower a Red zone** (ADR 0022 role, not the device). A Nurse may lower Yellow → Green. The form offers a Nurse no lower zone than Red when the suggestion is Red, with the text "Only a doctor can lower Red".
3. **An incomplete suggestion counts as Yellow** for this rule: choosing Red or Yellow is raising (one tap); choosing Green is lowering (reason needed, counted in the lowering rate).
4. **Lowering reasons** (fixed codes, one list shared by the API and the form):
   `remeasured_normal` (re-measured: the reading is now normal) · `normal_for_patient` (normal for this patient, e.g. long-term low oxygen) · `wrong_reading` (device fault or measuring error) · `doctor_advised` (doctor reviewed and advised) · `clinical_judgement` (note required) · `other` (note required).
   Stored as `override_reason_code` + `override_note`; a missing note where one is required is kept and flagged `override_note_missing`. A Doctor who lowers gives a reason from the same list.
5. **Fail safe on the server.** A Nurse's lowering of a Red zone that still arrives (an old app version, an offline device) is **stored as entered**, never rejected, so no clinical data is lost. The zone that drives every board and list stays **Red**, the triage gets the flag `red_lowered_without_doctor`, and the board pins it in "Needs doctor now" with the ADR 0019 §5 mismatch label ("Nurse chose ● Green · Rules say ▲ Red"). A missing or unknown reason code is stored as `other` with the flag `override_reason_missing`; it never changes the zone.
6. **Measurement.** The seven-site overview shows, per site and period, the lowering rate (lowered triages ÷ all triages) and its split by reason. Per-triager rates are an API query for the ClinicalArchitect role only, with each triager shown as a stable per-site code ("Nurse 07"), never a name. No screen ranks named staff.
7. **History is kept.** Triages are append-only, so existing rows are **not** updated. They keep their joined `override_reason` text, which is now read-only history. One mapping serves both an older app that still sends joined text and reports over old rows: `Re-measured` → `remeasured_normal`, `Known baseline` → `normal_for_patient`, `Clinical judgement` → `clinical_judgement` (text after "Label:" becomes the note); any other text becomes `other` with the text as the note.
8. **Re-triage** follows the same rules.

## Consequences
- PR A (server): reason codes and migration, the Red-lowering rule and flag, the zone used by the board. Tests first: a Nurse lowering Red keeps the board zone Red; a Doctor lowering Red changes it; raising needs no reason; incomplete → Green needs a reason; an older app's joined text maps to each code.
- PR B: lowering-rate queries, form changes (one-tap raise, reason codes, no lower zone than Red for a Nurse), the board label for `red_lowered_without_doctor` ("Nurse chose ● Green · Rules say ▲ Red", from the alert's confirmed zone), a marker on a lowered Red in the patient view's triage history, and the per-site panel on the seven-site overview.
- Hazard log: new row H31 (Red patient lowered without a doctor); H16 (over-triage flood) gets the per-site lowering rate as its monitor.
- A Nurse who disagrees with a Red suggestion saves Red and asks the doctor, who re-triages. In a busy ED this adds one step for the most urgent group only.

## Considered options
| Option | Why not |
|---|---|
| Any triager may lower any zone with a reason (as before) | Leaves the worst error (Red → Green) to one person with one tap; the hazard log scores it 15. |
| Nurse may lower one step only (Red → Yellow allowed) | Still lets a Red patient leave the Red area without a doctor. |
| Server rejects a Nurse's lowering of Red | Loses the whole triage (vitals, times) from an offline device; losing data is a hazard too. |
| Store the Nurse's lowered zone and only flag it | The board would show a less urgent zone than the rules: against the fail-safe rule. |
| Per-nurse rates by name on a dashboard | Staff who feel ranked stop lowering even when right, which floods the Red area (H16); a safety reviewer needs a pattern, not a name on a screen. |
| Keep "incomplete" needing a reason for any choice | Slows the safe choice, and a triager who often picks Green with missing values would never show in the lowering rate. |
