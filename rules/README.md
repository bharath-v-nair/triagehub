# rules

Rule versions of the G.O. 998/2020 Triage Format and the one evaluator both hosts run (ADR 0007, ADR 0015 B1–B3, ADR 0017).
Versions are immutable: v1 stays as published for replay; **v2** (step R1) is the one sites roll out now.
**Provisional: demo only, not clinically approved.**

| Path | What |
|---|---|
| `v1/rule-set.json` | The rule version: inputs and their types, required inputs, 122 rules (one per form item, 88, with the form's id, wording and section; plus 34 labelled gap fills and alerts) |
| `src/evaluator.js` | Lint (restricted operators, null guards, no condition that can hold for a missing value, checked again on all-null inputs), input normalisation (absent → `null`), required-input check, rule evaluation, highest zone wins. JSON text in, JSON text out |
| `vendor/json-logic.js` | json-logic-js 2.0.5 (MIT), the exact npm file; `SHA256SUMS` pins it. .NET embeds this file and `src/evaluator.js` (Jint) |
| `v2/rule-set.json` | Version 2: v1 plus the explicit `noPulse` finding (Red; with unresponsive, the "No pulse on arrival · doctor now" alert) and the `cervicalSpine` answer (no / suspected / not assessed, required) in place of the `cervicalSpineInjury` tick box |
| `golden/v1-cases.json`, `golden/v2-cases.json` | Golden cases: the spec for each version (v2 carries v1's cases over, plus `NP-*` no pulse and `CS-*` cervical spine) |
| `golden/v1-results.json`, `golden/v2-results.json` | The evaluator's exact output per case. Vitest and the .NET tests both compare with them byte for byte |
| `golden/r15-comparison.json` | R15's independent cases vs v1: every zone disagreement and why |

`npm test` runs the browser host; `dotnet test --project tests/TriageHub.Rules.Tests` runs the server host on the same files.
After a reviewed rule change, `npm run snapshot -- v2` rewrites `golden/v2-results.json`. A new version gets a new folder, cases and snapshot; a published one never changes.

## How a suggestion is made
- Every rule is checked. Red if any Red rule fires, else Yellow if any Yellow rule fires.
- Otherwise Green only when a Green item fired, no required input is missing and no value is invalid; else **incomplete** (the nurse decides).
- Invalid values (wrong type, outside the declared range, e.g. GCS outside 3–15, SpO2 over 100, or a list item no rule knows) are reported in `invalidInputs` and treated as missing.
- A declared "not known" answer (`{"type": "enum", "values": [...], "unknown": ["not_assessed"]}`, v2's cervical spine) is valid and kept in the record, but read as missing; the linter refuses a rule that tests it.
- The Yellow and Green physiological checklists are identical on the form, so they are `screen` items: shown, no zone effect.
- Alerts (GRBS 54–69 mg/dL, neonate, age not entered) are shown and never change the zone. Black is never suggested.
- Inputs: `ageMonths` and `sex` come from the patient record (S14); `pregnancy` from the triage form is the only pregnancy source.
  Pregnancy is required for anyone not recorded as male aged 12–50 years (144–611 months).
- Missing age fails safe (ADR 0007 note, 26 Oct 2026): the adult rules apply when `ageMonths` is null (age null or ≥ 216 months) and the alert `gap_age_missing` says so. Age stays a required input, so the result is never Green without it. Child bands and pregnancy rules still need the age or pregnancy value. The linter allows `=== null` only in that adult guard (exact shape) and in alerts, which never set the zone.

## Gap fills (provisional; sources in each rule's `source`)
- Unassigned form values resolve upward (ADR 0015 B3): SpO2 95, SBP 90, GCS 12, SBC 15, 5 stairs, 3× height, 20% burn → Red; 10% burn → Yellow; airway threatened / obstructed → Red.
- Children (< 18 years, `ageMonths` < 216): the adult RR, SpO2, PR, SBP and DBP numbers do not apply; the child bands of ADR 0007's cited source (R9 §3.1, rules K-12 to K-15) do. Stridor, AVPU / GCS, SBC and every complaint, injury and mechanism item apply at all ages.
- Pregnancy: the CEmONC 2024 Red values of ADR 0007's cited source (R9 §3.3) on top; temperature drives no rule (ADR 0007).
- GRBS < 54 mg/dL → Red; GRBS is never required (ADR 0007 note, ADR 0017).
- v2: an explicit "No pulse" → Red at every age (the form's PR < 60 /min covers it); with P or U on AVPU, or GCS 12 or less, the alert behind "No pulse on arrival · doctor now" (ADR 0019 §12). Never Black, never from a blank pulse (H24).
