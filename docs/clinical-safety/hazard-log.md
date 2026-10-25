# Clinical hazard log

25 Oct 2026. Structure modelled on NHS DCB0129 (manufacturer clinical risk management). DCB0129 is a UK standard, not Indian law; it is used as a defensible template. In production a named Clinical Safety Officer (a clinician) owns this log and signs it; the author maintains it. Sources: `internal research notes`, `docs/sources/triage-clinical-rules.md`.

## Intended use
TriageHub records ED triage under Kerala G.O. 998/2020 and **suggests** a zone from the Triage Format. **A nurse confirms every zone; a doctor records every disposition and every death.** It does not diagnose, treat, or declare death. Rule v1 is provisional (demo only, not clinically approved). Software that supports triage decisions may be a medical device under India's Medical Devices Rules 2017; the class depends on intended use and must be determined by the regulatory owner before clinical use.

## Risk matrix (proposed; to be approved by the clinical owner)
Likelihood: 1 very rare · 2 rare · 3 possible · 4 likely · 5 frequent. Severity: 1 minor (no harm) · 2 minor harm · 3 moderate (delayed care, recoverable) · 4 major (serious deterioration) · 5 catastrophic (death or permanent harm).

| Risk = L × S | Band | Rule |
|---|---|---|
| 1–4 | Acceptable | Monitor |
| 5–9 | Tolerable | Reduce as far as practicable; Clinical Safety Officer accepts |
| 10–14 | Undesirable | Must be reduced before release |
| 15–25 | Unacceptable | Release blocked |

## Hazards
Initial = before controls; Residual = after controls.

| ID | Hazard | Cause | Possible harm | Initial L×S | Controls | Evidence | Residual L×S | Status |
|---|---|---|---|---|---|---|---|---|
| H1 | Wrong suggested zone (too low) | Rule error, wrong threshold, wrong version published | Under-triage → delayed care for a critical patient | 3×5 = 15 | G.O. thresholds kept exactly; gap fills cited and marked; per-rule golden coverage (every rule fires in a case, every numeric boundary both sides; ADR 0015 B2) must pass to publish; sign-off by clinical architect; nurse confirms; "raise, never lower" | golden-case CI; publish test | 2×5 = 10 → reduce further with clinical review of v1 | Open (needs clinical sign-off of v1) |
| H2 | Missing value treated as normal (or as zero, firing a wrong rule) | Vital not measured, field left empty; `null < n` is true in JsonLogic | Wrong zone | 4×5 = 20 | Missing = explicit null; every numeric comparison guarded by `!== null` (linted); "incomplete" forces a nurse decision; Green needs every required value (ADR 0007, 0015 B1) | absent / null / 0 fixtures for every numeric rule | 2×4 = 8 | Controlled |
| H3 | Child evaluated with adult thresholds | Age missing or wrong unit (months vs years) | Under- or over-triage of a child | 3×5 = 15 | Age in months required; child bands; neonates flagged for a separate pathway; age shown on the form beside the suggestion | child-band golden cases (step 1.4) | 2×4 = 8 | Controlled (paediatric source choice pending) |
| H4 | Pregnancy red flags missed | Pregnancy status not recorded | Delayed obstetric emergency care | 3×5 = 15 | Pregnancy status required for women 12–50; obstetric rules on top of adult/child rules | pregnancy golden cases (step 1.4) | 2×4 = 8 | Controlled |
| H5 | Re-triage not done | Reminder missed, interval wrong, list not seen | Deterioration while waiting unnoticed | 4×4 = 16 | Due/overdue timers (text + colour) on list and board; checker every 30 s; intervals per zone (provisional: Yellow 15, Green 60, Red flagged at 15) | N31 test; board E2E | 3×3 = 9 | Open (intervals need clinical approval) |
| H6 | Stale data on an offline tablet | Network loss; device shows old board | Decisions on outdated zones | 3×4 = 12 | Offline banner with data age; local writes still shown; sync on reconnect; server re-evaluation | offline chaos tests | 2×3 = 6 | Controlled |
| H7 | Lost triage record | Device cleared, storage evicted, sync failure | Assessment lost; repeat delay; trial data gap | 3×4 = 12 | Outbox with retries; `storage.persist()` checked and shown; backlog alert at 10 min; paper fallback | N11–N13; ops alert | 2×3 = 6 | Controlled |
| H8 | Wrong patient (mix-up) | Similar names, wristband linked to wrong arrival, unknown patients | Treatment given to the wrong person | 3×5 = 15 | Token + name + age + sex on every screen; wristband scan; unknown-patient labels; link-UHID audit; confirm-patient step before triage save | E2E; usability drill | 2×5 = 10 | Open (usability drill needed) |
| H9 | Duplicate arrivals | Retry creates two registrations | Two records, one patient forgotten on the board | 3×3 = 9 | Idempotency keys; duplicate-candidate warning on search | idempotency tests | 1×3 = 3 | Controlled |
| H10 | Device and server disagree | Different evaluator behaviour | Different zone after sync | 3×4 = 12 | One evaluator in both hosts (Jint); mismatch flag + safety review; golden cases in both suites | rules.mismatch metric | 1×4 = 4 | Controlled |
| H11 | Alert or overdue state not noticed | Colour-only cues, glare, colour-blind user | Delayed care | 3×4 = 12 | Text + icon + colour; contrast checks; large type; single pulse for critical | axe; design review | 2×3 = 6 | Controlled |
| H12 | Lock-out during an emergency | Forgotten PIN, server unreachable | Delay in recording; staff workarounds | 3×3 = 9 | PIN works offline; another nurse can resume their own session; paper Triage Format fallback; 15-min ceiling, short PIN | drill | 2×2 = 4 | Controlled |
| H13 | Charting under another nurse's identity | Unlocked shared device | Wrong accountability; audit unusable | 4×3 = 12 | Hide-on-idle, switch-user button, author + editor recorded | lock E2E | 2×3 = 6 | Controlled |
| H14 | System outage | API/DB down, KSDC network | ED reverts to paper; data gap | 3×4 = 12 | Offline-first tablets; 99.5% target; restore drill; paper fallback SOP; key-in of paper forms later (control-period workflow reused) | N14–N17 | 2×3 = 6 | Controlled + Ops |
| H15 | Black recorded wrongly | Data entry error or automation | Resuscitation stopped wrongly; medico-legal harm | 2×5 = 10 | Black never suggested; the DEO can only flag "awaiting doctor" (no zone); only a doctor's disposition (died / brought dead) sets it; Kerala DME brought-dead process followed; audit | rules + permission tests | 1×5 = 5 | Controlled |
| H16 | Over-triage flood | Over-sensitive gap fills | Red area overloaded; real Reds delayed | 3×3 = 9 | Override with reason; safety review of override rates (S13); thresholds reviewed with real data | override report | 2×3 = 6 | Monitor |
| H17 | Unapproved rule version in use | Draft used in training mode leaks to live | Unvalidated logic | 2×4 = 8 | Training mode separate; devices refuse unknown versions; version shown on every triage | tests | 1×4 = 4 | Controlled |
| H18 | Display reveals or confuses tokens | Token reused, display out of sync | Patient misses call; privacy | 3×2 = 6 | Daily token sequence; display catch-up by version; tokens only | display E2E | 2×2 = 4 | Controlled |
| H19 | Clinical command stuck on a device | Sync error, 401/403 after idle, server rejection | Red triage never reaches the board | 3×5 = 15 | Signed commands accepted within shift validity; clinical commands never rejected for content; 60 s on-device alarm; ops alert on backlog at last contact (ADR 0015 B5, B6) | sync error-class tests; B5 scenario test | 1×5 = 5 | Controlled |

## Clinical-owner decisions before any real use
From R9 §8: choose one paediatric source; approve adult gap-fill cut-offs (HR, temperature, glucose, pain) and whether isolated failures are Yellow or Red; approve re-triage minutes; confirm exact G.O. checklist labels from the original form; approve the brought-dead procedure and who may record death at each site. Also: approve this risk matrix; name the Clinical Safety Officer; complete the usability drill (H8).

## Clinical safety case report (outline, Phase 5)
System and intended use · clinical context and users · governance and Clinical Safety Officer · hazard identification method · this log and its evidence · verification and validation results · residual risks and why acceptable · deployment conditions (training, paper fallback, MDM) · monitoring and incident reporting · change control · conclusion.

## Review
At each phase start, after any rule version, and after any incident.
