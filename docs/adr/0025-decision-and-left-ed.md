---
status: accepted
date: 2026-12-10
---

# 0025 The doctor's decision is separate from the patient leaving the ED

Amends LLD §4.3 (status machine), ADR 0024 (one sentence, see "Conflicts"), and the `CONTEXT.md` terms Disposition and Length of stay. Keeps ADR 0015 B7 and B10 and ADR 0017 §4 as they are. Step W9 of the portfolio plan.

## Context
Until now one tap did two things: a doctor's disposition recorded the decision **and** closed the arrival, so the patient left every board at once. In a Kerala government ED these are two moments, often hours apart. "Admitted, waiting for a bed" (boarding) is the longest one: the patient is still in the ED, still needs observation, and the time is a measure the trial and the hospital care about. A discharged or referred patient also waits (papers, ambulance) before leaving.

## Decision
1. **Two records.** The **Disposition** (the decision) stays as it is: one per arrival, doctor only, the same nine kinds, first wins, a second is a `sync_conflict` (ADR 0015 B7). A new **Left ED** record (`triage.ed_exit`, one per arrival) says when the patient physically left. Only Left ED closes the arrival.
2. **Status.** First triage → `waiting`; first doctor contact → `in_treatment`; disposition → **`decided`**; Left ED → `closed` (stage likewise `decided`, then `closed`).
3. **Who records what.** Disposition: doctor only (unchanged). Left ED: **nurse or doctor** (nurses move patients to wards and see them out). Left ED needs a disposition first (409 `decision_required`): a patient never leaves a board without a doctor's decision. A second Left ED is 409 `left_ed_exists` and changes nothing. A Left ED time before the decision is stored as the decision time and flagged `left_before_decision`.
4. **Absconded** is decision and exit at once: the patient is already gone, so recording it also writes Left ED at the same time and closes the arrival.
5. **Death** (died in ED, brought dead) is only a decision value here. It sets Black (B10) and stops the re-triage timer; the arrival stays open until Left ED (body moved). Rules for who confirms a death and how (doctor PIN, brought dead) are step W11, not this ADR.
6. **Boarding clock.** For `admitted_ward` and `admitted_icu`, boarding time = disposition time → Left ED time. Length of stay = registration → Left ED. Door-to-decision = registration → disposition.
7. **Boards (fail safe).** A decided patient who has not left stays on the board, the staff wall board and the re-triage list, in their own zone, with their re-triage timer and alerts running (they are still in the ED and can get worse). The row adds a quiet chip: "Waiting for bed 2 h 10" for an admission, else "Discharged · not left 25 min" (decision word + time since the decision). On the waiting-room TV a decided patient shows as "with a doctor" (a death decision: removed, as before). A re-triage after the decision is normal and raises no alert; one after a death decision or after Left ED keeps the `after_disposition` alert. A later triage never turns a Black arrival back to a colour.
8. **Migration.** Every existing disposition was a combined decision-and-exit. The migration writes one Left ED row per existing disposition, at the disposition's time, by the same doctor, flagged `migrated_combined_disposition`; those arrivals stay `closed`. No arrival changes status.

## Conflicts with earlier decisions (stated, not silently re-decided)
- **ADR 0024, "Why 24 h?"** says "Boarders (admitted, waiting for a bed) get a disposition, so they leave the board." That is no longer true: they stay until Left ED. ADR 0024's rule itself is unchanged: "open over 24 h" still means **no disposition**, so a decided boarder past 24 h stays in their zone with the boarding chip, not in the "check" group.
- **`CONTEXT.md`**: Disposition was "how an arrival ends"; it is now "the doctor's decision". Length of stay ended at the disposition; it now ends at Left ED.
- **eHealth visit summary (ADR 0017)** is still sent after the disposition, and its Encounter end is still the disposition time. Sending the Left ED time is a follow-up, not this step.

## Why (interview answer)
- *Why not a status field you overwrite?* Two append-only facts with their own times and authors give the boarding time for free and keep the audit trail; an overwritten status loses when it changed and who changed it.
- *Why must Left ED wait for a decision?* Fail safe: a nurse's tap must never make a patient vanish before a doctor has decided. W10's "left without being seen" is a separate, explicit path.
- *Why keep the re-triage timer for a decided patient?* A boarder can deteriorate for hours. Hiding their timer would make them look less urgent than they are.

## Consequences
- A decided patient whose Left ED is never recorded stays on the boards indefinitely (visible, not hidden). The fix is the Left ED button, not a timeout.
- Synthetic data writes a Left ED row for every closed arrival.
