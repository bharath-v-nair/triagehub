---
status: accepted
date: 2026-10-25
revised: 2026-10-25 (from R9 clinical sources and R10 library check)
---

# 0007 Triage rules: versioned data (JsonLogic), one evaluator run on device and server

## Context
The suggested zone comes from the G.O. 998/2020 Triage Format. Rules will change during the trial, and every triage must be explainable later: which logic, which version, which rule fired. Offline devices must compute exactly what the server computes (ADR 0005). No AI makes triage decisions.

Two findings shaped this version:
- **R10:** the two JsonLogic libraries disagree. On the shared classic test suite, `json-logic-js` passes 278/278 and the .NET `JsonLogic` (json-everything) passes 270/278; they also differ on truthiness (`{}`) and null comparisons. Two evaluators would need constant drift testing for safety logic.
- **R9:** G.O. 998/2020 gives only adult RR 10–24, SpO2 > 95%, SBP > 90 and AVPU/GCS. It has no heart rate, temperature, glucose, pain, child or pregnancy thresholds, and no re-triage minutes. Those gaps must be filled from cited sources and marked as such.

## Decision
**Rules are data**
- A rule set is an ordered list of rules: id (e.g. `K-03`), zone, description, condition in **JsonLogic**, source citation, and a "G.O." or "gap fill" label.
- **Highest zone wins.** All rules are checked; the most acute match is suggested, and every fired rule is shown to the nurse.
- **Missing is unknown, never normal.** If a required age-appropriate measurement is missing and no Red/Yellow rule fires, the suggestion is **"incomplete"**: the nurse must choose the zone with a reason. GREEN needs every required value present.
- **Raise, never lower:** a complaint discriminator can raise the zone above what the vitals say; nothing lowers it automatically.
- **BLACK is never suggested.** Only a clinician records death (Kerala DME manual: casualty death vs brought-in-dead handling); until then the patient is Red.
- **Branches by age and pregnancy:** adult (≥ 18), child bands (< 1, 1–5, 6–12, 13–17 years; neonates flagged for a separate pathway), pregnancy rules applied on top. Age and pregnancy status are required inputs.

**One evaluator, two hosts**
- The browser runs **`json-logic-js`** (MIT). The server runs **the same `json-logic-js` file inside .NET through Jint** (a JavaScript interpreter for .NET, BSD-2). Same code, same answers: the drift problem disappears instead of being tested for. Verify Jint's licence and version at build.
- **Restricted operator set** (`and`, `or`, `!`, `===`, `!==`, `<`, `<=`, `>`, `>=`, `in`, `+`, `*`, `var`); no truthiness tests; **every numeric comparison is guarded by `!== null`** and absent inputs are passed as explicit `null` (ADR 0015 B1). A linter rejects other operators and unguarded comparisons before a version can be published.
- Golden cases still run in both the Angular and .NET test suites, as proof.

**Versions and sign-off**
- Versions are immutable: draft → test → publish. Publishing needs the clinical systems architect's sign-off and every golden case passing.
- Every triage stores the rule version id, inputs, suggested zone (or "incomplete"), fired rules and confirmed zone (plus override reason).
- Rollout per site with an effective-from time; devices refuse to suggest from an unknown version.

**Version 1 content** (revised from R12: the actual G.O. 998/2020 form, `docs/sources/go-998-triage-format.md`)
- R12 transcribed the real Triage Format. It is far more complete than earlier summaries: **Red physiology** = noisy breathing/stridor, RR < 10 or > 24, SpO2 < 95%, PR < 60 or > 100, SBP < 90 or > 200, DBP > 120, P/U on AVPU or GCS < 12, cervical spine injury with SBC < 15; **Yellow/Green physiology** = patent airway, RR 10–24, SpO2 > 95%, SBP > 90, V on AVPU or GCS 13–14, SBC > 15; plus **Red, Yellow and Green complaint, trauma and mechanism lists** (e.g. chest pain, snake/scorpion bite and active seizure are Red; post-ictal, drug overdose and minor head injury are Yellow; fever, cough/cold and abrasions are Green). **Where R9 conflicts with the form, the form wins** (R9 treated heart rate as missing and put chest pain and snakebite in Yellow).
- **Every form item becomes one rule**, with the form's exact label and section as its source. Highest zone wins.
- **Yellow vs Green** (the form prints identical physiology for both): Yellow if any Yellow complaint, injury or mechanism is ticked; Green only if Green items alone are ticked; no item ticked → "incomplete" (nurse decides).
- **Values the form leaves unassigned resolve to the more urgent zone** (gap fill, labelled): SpO2 exactly 95, SBP exactly 90, GCS exactly 12, SBC exactly 15, a fall from exactly 5 stairs or 3× height, a burn of exactly 20% BSA → Red; a burn of exactly 10% → Yellow (ADR 0015 B3).
- **Remaining gap fills** (cited, marked provisional): child physiology bands for age < 18 replace the adult numbers (WHO/ICRC IITT + PALS hypotension, R9 §3), while the form's complaint lists still apply; pregnancy Red flags from the 2024 NHM/NHSRC CEmONC curriculum on top of the form's "Amenorrhoea with Bleeding PV" (Red) and "Pregnancy with Injury" (Yellow); ~~glucose < 3 mmol/L → Red~~ GRBS < 70 mg/dL (ADR 0017; see Revisions). Temperature and pain are recorded but drive no rule (the form's own fever and pain items cover them).
- Re-triage intervals (provisional; the G.O. says only "periodically as appropriate"): **Red** continuous care, flagged if no observation in 15 min; **Yellow** every 15 min; **Green** every 60 min (CTAS levels 2 and 4; Indian obstetric pathway).
- Golden cases are rebuilt from the form (R9's 30 cases are superseded where they conflict); an independent set from research R15 serves as a second-party check.
- Marked **"v1 provisional: demo only, not clinically approved"** in the app. Owner decisions for the clinical team: the boundary rule above, one paediatric source, re-triage minutes, the brought-dead procedure, and whether PR > 100 alone should stay Red (it will over-triage; tracked in hazard H16).

## Considered options
| Option | Why not |
|---|---|
| Hard-coded C# | A clinical change needs a deploy; past triages can't show which logic they used; can't run offline in the browser. |
| json-logic-js in the browser + json-everything in .NET | Two evaluators that measurably disagree (R10). |
| Rules engine (NRules, Drools-style) | .NET-only or JVM; can't run on the device. |
| Our own expression language | Two interpreters to write and keep identical. |
| C# compiled to WebAssembly | Large download on tablets for a small rule set. |

## Consequences
- The server depends on Jint for one job; it is isolated in the Rules module behind `IRuleEvaluator`.
- The rules workbench (S12) edits rules through forms, never raw JSON for clinicians.
- The safety review (S13) can replay any past triage against any version.
- Hazard log covers: wrong rule published, stale version on a device, missing value treated as normal, child evaluated with adult rules, unapproved gap-fill thresholds.
- 26 Oct 2026: missing age → the adult limits apply and the alert `gap_age_missing` ("Age not entered: adult limits used; enter age or estimated age") is raised (fail-safe; extends the "unassigned values resolve to the more urgent zone" rule). The adult bands are the most sensitive, so a child is over-triaged, never under-triaged. Child bands and pregnancy rules are unchanged. Provisional.

## Defending it (likely drill-downs)
- *How do you know the device and server agree?* They run the same evaluator code; golden cases prove it in both test suites; the server re-evaluates on sync and flags mismatches.
- *Why run JavaScript inside .NET?* For safety logic, one implementation beats two that must be kept identical; R10 measured the two libraries disagreeing.
- *Where do the thresholds come from?* The G.O. form itself, item by item; the few gaps (children, pregnancy, exact boundary values, GRBS) cite their source and are marked provisional.
- *What did you do when sources disagreed?* A secondary summary missed the form's heart-rate and complaint rules; I transcribed the original scanned order and made it the only source of truth for v1.
- *Can the app declare a patient dead?* No. Black is clinician-recorded only.

## Revisions
- 25 Oct 2026: **ADR 0015** (Phase 0 review resolutions) overrides conflicting text here.
- 26 Oct 2026: **ADR 0017** (Kerala practice). (1) **GRBS in mg/dL replaces the mmol/L glucose gap fill.** Input `grbsMgDl` (optional; the form prompts for it with altered sensorium, seizure or a known diabetic) replaces `glucoseMmolL`. Rule `gap_grbs_below_54_mg_dl`: GRBS < 54 mg/dL (the old 3 mmol/L cut-off, unit-converted), guarded by `!== null` (ADR 0015 B1), fires Red, still a provisional gap fill; 54 does not fire. GRBS 54–69 mg/dL shows a doctor alert with no zone effect (< 70 is the Indian hypoglycaemia alert level, R19 §4). GRBS is never a required input, so a missing GRBS never makes a suggestion "incomplete". Decided 26 Oct (owner): keep the approved cut-off rather than raise it to 70, which R19 gives as an alert level, not a triage rule; clinical sign-off still pending (hazard log, H16). (2) **SBC is shown only with cervical-spine injury**, as in the G.O.: it is a required input only when `cervicalSpineInjury` is true and is null otherwise. (3) Temperature is now required on the form ("could not measure" allowed for an unstable Red patient) but still drives no rule and is not a rule required input. Golden cases R15-55 / R15-56 were converted to GRBS 53 / 54 mg/dL.
- 9 Nov 2026: **Rule version 2** (plan step R1; ADR 0019 §12 assigned it to a rules step). Version 1 stays published, unchanged, for replay. (1) New input `noPulse` (the nurse's explicit "No pulse" finding): rule `gap_no_pulse` fires Red at every age (provisional gap fill: the form's PR < 60 /min covers an absent pulse); alert `alert_no_pulse_unresponsive` (with P or U on AVPU, or GCS 12 or less) drives the "No pulse on arrival · doctor now" marker; never Black; a blank pulse never fires either (H24). Pulse is not required when `noPulse` is true. (2) `cervicalSpine` (No / suspected / not assessed) replaces the boolean `cervicalSpineInjury`, whose unticked state could not be told from "not assessed": it is a required input for every patient, and "not assessed" is a declared unknown value the evaluator reads as missing (it never fires a rule and never allows Green); SBC is required only with "suspected". (3) The evaluator accepts `{"type": "enum", "values", "unknown"}` inputs, and the linter refuses a rule that tests an unknown or undeclared value. v1's golden results are byte-identical under the new evaluator. Dev sites roll v2 out from 9 Nov 2026. Clinical sign-off still pending (provisional, demo only).
