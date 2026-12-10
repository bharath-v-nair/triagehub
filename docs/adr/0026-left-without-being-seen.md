---
status: accepted
date: 2026-12-10
---

# 0026 Left without being seen: three calls, presumed left, a nurse confirms

Builds the Call action of ADR 0016 and the one-tap action ADR 0024 §1 left for later. Adds one exit path to ADR 0025 (see "Conflicts"). Step W10 of the portfolio plan.

## Context
Patients who wait for long often go home without telling anyone. Today nothing records that: the arrival stays open with no decision, ends up in the "open over 24 h: check if still here" group (ADR 0024) and is never closed, because ADR 0025 lets Left ED close an arrival only after a doctor's decision. No doctor has seen these patients, so no doctor can decide for them. ADR 0016 planned a Call action and "after 2 re-calls … please check with staff"; it was never built.

## Decision
1. **Call.** A nurse or doctor taps **Call** on a waiting patient: `POST /arrivals/{id}/calls` with `action: "called"`. Each call is an append-only `triage.patient_call` row (who, role, when). A call within 2 minutes of the last counted call is stored but not counted (a double tap, or a call still on the TV banner, ADR 0016). `arrival_state.unanswered_calls` and `last_called_at` follow the counted calls. A back-dated call the server cannot check (no device clock) counts at the time it arrives, so three replays in one second are one call.
2. **Who can be called.** Triaged (an untriaged patient is called for triage, 409 `not_triaged`), not yet seen by a doctor, no decision, not closed, not Red (as ADR 0024 counts it: the zone, the rules or a nurse's lowering of Red) and not "no signs of life". A Red patient never waits in a queue; a Red or "no signs of life" patient who is missing is the doctor's to record (absconded). Refused with 409 `not_callable`.
3. **Presumed left.** After 3 unanswered calls the board shows **"Presumed left — check the hall"** with two buttons, **Confirm left** and **Still here**. This is a prompt, not a state change: the patient stays in their zone, on every board and the TV, with the re-triage timer and alerts running, until a nurse confirms.
4. **Still here (undo).** `action: "still_here"`, or any sign the patient is present (a triage, a doctor contact via `/seen`, or a doctor's assessment or treatment), sets unanswered calls back to 0 and stores `last_present_at`. A call made at or before that time (an offline tablet syncing late) is kept but never counted. "Still here" is refused only once the patient has left, so a prompt can always be cleared. The prompt itself shows only while the patient is still callable. Nothing else changes: same zone, same arrival time, same re-triage clock, because none of them were touched.
5. **Confirm left = LWBS.** `POST /arrivals/{id}/lwbs`, nurse or doctor, after one hall check. It writes the ADR 0025 Left ED row with `kind = 'lwbs'` (the normal one is `after_decision`) and **no disposition**, and closes the arrival. Allowed only when the patient is callable (rule 2) **and** either has 3 unanswered calls or has been open more than 24 h (ADR 0024's "check" group, where the age is the evidence). Otherwise 409 `calls_required`. The LWBS time is never before the arrival or the last counted call. A doctor-seen patient is 409 `doctor_seen` (the doctor records absconded or LAMA); a decided one is 409 `decision_exists` (use Left ED).
6. **Over-24-h group.** Each row in "Open over 24 h: check if still here" gets a one-tap **Mark left** (with the same confirm step), the same `/lwbs` call. Red and "no signs of life" rows are never in that group (ADR 0024), so never get the button.
7. **After confirming.** Closed is final, as every Left ED. A patient who comes back after that is registered again as a new arrival and triaged again (fail safe: a fresh triage, not an old zone).
8. **Counting.** LWBS in reports = Left ED rows with `kind = 'lwbs'`, plus absconded dispositions with no doctor contact (the `CONTEXT.md` rule, unchanged).

## Conflicts with earlier decisions (stated, not silently re-decided)
- **ADR 0025 §3** "Left ED needs a disposition first" now has one exception: the LWBS path of rule 5, which needs 3 unanswered calls or 24 h instead, and only before any doctor contact. ADR 0025's own "Why" already named W10 as "a separate, explicit path".
- **ADR 0016** "after 2 re-calls the token returns to waiting with a note": the token never left the queue here, so there is nothing to return; the note is the "Presumed left" prompt after the third call.

## Why (interview answer)
- *Why not close on the third call?* A call can be missed (toilet, X-ray, outside with family). The third call only asks a person to look; a nurse's confirm closes. Until then nothing about urgency changes.
- *Why no disposition?* A disposition is a doctor's signed decision. Making a nurse sign one for a patient no doctor saw would fake a clinical record. The exit row says what happened and who saw them go.
- *Why ignore calls 2 minutes apart?* Three taps in five seconds are not three calls. The 2-minute gap is ADR 0016's banner time.
- *Why allow it at 24 h without calls?* Those patients are almost all long gone (ADR 0024), and calling a 3-day-old token three times is theatre. The confirm step still names the token.

## Consequences
- Migration: `triage.patient_call`; `arrival_state.unanswered_calls` (0), `last_called_at` and `last_present_at`; `ed_exit.kind` (existing rows `after_decision`).
- New change type `PatientCalled` (not sent for a re-press that changes nothing); LWBS sends the existing `LeftEd` change, so boards drop the patient as for any exit.
- The 3 calls and the 2-minute gap are defaults to check with the trial team (as ADR 0016's).
