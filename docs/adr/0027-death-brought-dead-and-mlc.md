---
status: accepted
date: 2026-12-10
---

# 0027 Death, brought dead and MLC: the doctor's PIN again, a quiet place on the boards, paper stays the record

Builds on ADR 0015 B10 (only a doctor's disposition sets Black), ADR 0017 (MLC flag, Kerala disposition words) and ADR 0025 §5 (a death is a decision; the arrival stays open until Left ED). Covers what those leave open. Step W11 of the portfolio plan.

## Context
A death decision already exists (`died_in_ed`, `brought_dead`) and sets Black. Three gaps remain. (1) Anyone at an unlocked doctor workstation can record a death with one confirm tap, and a death cannot be undone. (2) The boards treat Black as "not triaged": the workstation board puts the body in the Not triaged group, the sign-in pulse counts it as Red. A body then looks like a patient who needs care, and the urgent groups look busier than they are. (3) A brought-dead arrival has no triage, yet its doctor time counts in door-to-doctor, and a wrong triage on it would count in the lowering rate.

## Decision
1. **Brought dead is an arrival with no triage.** The desk flag "no signs of life · doctor now" (B10) pins the arrival above the board. The doctor records `brought_dead`; no triage is needed or expected. The flag alone never sets Black.
2. **The doctor's own PIN, again (step-up).** A death decision (`died_in_ed`, `brought_dead`) needs a fresh PIN confirmation by the signed-in doctor. The app first calls `POST /session/confirm-pin` with the PIN. The server checks it against that doctor's shift PIN on this device. Wrong PINs count with resume failures (5 → blocked, 423 `pin_blocked`); a wrong one is 403 `pin_rejected`, audited `session.pin_failed`. A right one stores a one-use confirmation on the session for 2 minutes, audited `session.pin_confirmed`. The death disposition takes it. Without it: 403 `pin_required`, nothing written. The PIN never goes into a queued command, so it is never stored on the tablet. A nurse still gets 403 for any disposition.
3. **Offline.** A death cannot be recorded offline: the PIN step needs the server. Fail safe: the patient stays on every board as living, and the paper death register is kept as always.
4. **The earlier colour is never rewritten.** Triage rows are append-only. A death changes only the arrival's current zone (to Black) and stops the re-triage timer. Every earlier triage keeps its zone, author and time.
5. **MLC any time.** Possible MLC can be raised, and a doctor can confirm or clear it, at any point: before triage, after a decision, after Left ED (police intimation often comes late). Each action is an append-only `mlc_event` with who, role and when (ADR 0017's rules unchanged). The board row shows a badge: **MLC?** (possible), **MLC** (confirmed); none when cleared or never raised.
6. **Paper is the legal record.** The MLC register, the death register, death certificates and police intimation stay on paper. The app records and reminds. Under the death and MLC actions the patient view says: "The paper register is the legal record. This app records and reminds." A death row reads "Reported by Dr X · confirm in the death register".
7. **Nothing blocks body release.** Left ED (the body moved) after a death needs only the death decision. MLC status, police or a missing register entry never block it.
8. **Boards.** A recorded death (Black from a doctor's decision) leaves the zone groups and Not triaged. On the workstation board it goes in its own group at the bottom, "Deceased · body in the ED", with no timer and no alerts, until Left ED. The wall board shows one count line. The sign-in pulse counts it in none of Red, Yellow, Green or Waiting; it returns a separate `deceased` count. The waiting-room TV removes it (as before). Fail safe: only a recorded death moves a row. The desk flag stays pinned at the top; a failed PIN or an unsent death leaves the patient as living, in their zone, with timers.
9. **Counts.** A `brought_dead` arrival never counts in door-to-triage, door-to-doctor or the lowering rate. It still counts as an arrival. `died_in_ed` counts as normal: that patient was alive and triaged.

## Why (interview answer)
- *Why a PIN again when the doctor is already signed in?* Shared workstations: the last person may have walked away. A death cannot be undone, so it gets a step-up, like "sudo" or GitHub's sudo mode. The PIN is the ADR 0009 one: no new secret to remember.
- *Why a one-use, 2-minute confirmation instead of the PIN in the request?* Writes go through an outbox that stores the command on the tablet. A PIN must never be stored there. The confirmation lives on the server, is used once and expires.
- *Why not block body release until MLC is confirmed?* The law already has a process on paper. An app that blocks a body at the mortuary door would be worked around within a day, and then nobody trusts it.
- *Why a separate group for the dead?* A body in "Not triaged" looks like a patient waiting too long. It pulls staff away and hides real waits.

## Consequences
- Migration: `identity.device_session.pin_confirmed_at`.
- Older apps that post a death without the PIN step get 403 `pin_required`; nothing is written and the patient stays visible.
- The 2-minute window is a default to check with the trial team.
