---
status: accepted
date: 2026-12-09
---

# 0024 Boards: patients open over 24 h, long durations, untriaged waits and old tokens

Amends ADR 0019 §2 and §10 (board and staff wall board). Hazard H32.

## Context
In a demo the staff wall board (`/wall`) became unusable: 41 arrivals from a synthetic load three weeks earlier had no disposition, so they stayed "in the department" for 26 days. The TV said "68 in department" and "Too many to fit · some who need action are not shown"; most Yellow tiles read "re-triage late 37899 min"; token 101 appeared twice; a patient waiting 118 min for triage sat in plain grey. The data was synthetic, but a real ED hits the same gaps: patients who leave without anyone recording a disposition are common, and tokens restart every day.

## Decision
1. **Open over 24 h = "check: still here?"** An arrival with a known arrival time, open more than `STUCK_AFTER_MIN` (24 h, one named constant), with no disposition:
   - **Staff wall board:** not a tile; not counted in "in department" or "too many to fit"; not in "Needs doctor now". One line instead: "N open over 24 h · nurse in charge: check who has left".
   - **Workstation board:** its own group at the bottom, "Open over 24 h: check if still here", each with its age; not in the zone groups, the filter counts or "Needs doctor now".
   - **Fail safe:** a Red patient (zone Red, rules say Red, or a nurse's lowering of Red) and a "no signs of life" arrival are never set aside. They stay in their zone, labelled "open 26 d · check". An arrival with no arrival time is never set aside (its age is unknown).
   - The one-tap "left without being seen" action comes later (step W10).
2. **Long durations:** one formatter (`duration.ts`) for every wait and lateness on the TV, the board and the patient view. Under 120 min "N min"; 2 h to under 24 h "2 h 05"; 24 h or more "N d". "re-triage late 37899 min" reads "Re-triage 26 d late".
3. **Untriaged wait:** a patient not triaged after `TRIAGE_TARGET_MIN` (10 min, one named constant) needs action: violet "Triage overdue N min" (N = minutes past the 10-min target), counted as late, critical past twice the target, and never behind "+N more". The G.O. sets no door-to-triage target, so 10 min (the Red doctor-wait target) is the fail-safe choice until the trial protocol sets one. It needs a nurse, not a doctor, so it is not in "Needs doctor now".
4. **Old token:** a token from an earlier IST day shows its date, "101 · 13 Nov", on the TV, the board and "Needs doctor now", so two patients with the same token never look like one.

## Why (interview answer)
- *Why hide anyone from a clinical screen?* The board's job is "who needs me now". Twenty-six-day-old arrivals are almost always data errors (left, no disposition). Shown as tiles they pushed real patients behind "+N more", which is the worse safety failure. They are not deleted or ignored: they are counted on one line that names who acts (the nurse in charge) and listed on the workstation board.
- *Why the Red exception?* Fail safe beats tidy. A wrongly hidden Red costs far more than one stale tile.
- *Why on the client?* The server already sends arrival times; all four rules are presentation of data the board has. One shared function keeps the TV and the board in step (ADR 0019 §2).
- *Why 24 h?* Long past any normal ED stay and past one day's token cycle, so the rule never touches a patient who is plausibly still being treated. Boarders (admitted, waiting for a bed) get a disposition, so they leave the board.

## Consequences
- Tests: unit tests for each rule and the formatter; wall E2E at 1920×1080 and 3840×2160 and board E2E at a workstation size.
- If the trial sets a door-to-triage target, change `TRIAGE_TARGET_MIN` and this ADR.
- An ED that keeps patients open over 24 h without a disposition (e.g. a long observation bay) sees them in the "check" group; W10's "left" action and the disposition screen are the fix, not a longer limit.
