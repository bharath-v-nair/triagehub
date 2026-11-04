---
status: accepted
date: 2026-11-04
---

# 0019 Design direction D, the board layout, units and a staff wall board

## Context
He rejected the built screens as "10–15-year-old software". ADR 0001 chose spartan/ui + Tailwind + AG Grid + ECharts, but no build step installed spartan/ui or AG Grid, so every screen is hand-written HTML. Step D1 compared five directions on the S5 board and S3 triage (`design/directions/`, screenshots in `design/directions/shots/`), with two independent design reviews (one with context, one blind) and human-factors research (`internal research notes`, spot-checked). spartan/ui 1.9.0 supports Angular 21–22 and Tailwind 4 (npm, 4 Nov 2026); 1.0 shipped June 2026.

## Decision
1. **Look: direction D.** Warm neutrals, slate text, one teal accent, IBM Plex Sans + IBM Plex Mono (tabular numerals); solid zone chips (shape + word); bold next action first.
2. **Board (S5): one table grouped by zone**, sticky group headers carrying the count, the zone's target ("target 10 min") and "N over target". Wait = elapsed minutes + a bar that fills to the target + text when late ("critical · 40 min over target"). Re-triage and status show only when they need action ("overdue 8 min", "With doctor", "Awaiting result"). **Amended 4 Nov (clinical feedback F20):** each doctor may switch their own workstation to **E, zone columns of cards**; D is the default and the only layout on shared screens (staff wall board, demo start). Both views use one sort and flag function and the same "Needs doctor now" panel; a column that overflows shows "+N more" so nobody is hidden.
3. **"With" column:** the doctor who has taken the patient (from `/seen` or the assessment's author). Shows nobody / one doctor at a glance.
4. **Colour:** zone colours mean zones only. Timer and urgency states (near, over, critical) use one violet family, always with text. Confirm is a neutral primary button with the zone chip inside ("Confirm ▲ Red"), never zone-coloured.
5. **Nurse vs rules mismatch:** labelled "Nurse chose ● Yellow · Rules say ▲ Red", pinned in "Needs doctor now", and sorted to the top of its zone group with a "Rules: Red" flag (fail safe: never looks less urgent).
6. **Role-only screens:** each role sees only its own screens (no cross-role menu); the server permission matrix is unchanged. The doctor's app is the board and the patient view.
7. **Less text:** no sort sentences, "Pinned until seen", repeated zone words, "Waiting doctor" on every row, arrival-time column, "No rule fired", developer notes or rule-version lines on working screens. One short legend line for the wait bar.
8. **Synthetic marker (amends ADR 0008's banner):** a small "Synthetic" tag beside the TriageHub name on every screen, and on every export, slip and printout, instead of a full-width strip.
9. **Units (Indian practice):** GRBS in mg/dL (already in the API). Temperature entered and shown in **°F by default**, °C as a per-site setting (admin screen S18, Phase 2; a config value until then). Stored as `temperatureC` to 2 decimals so the entered °F value round-trips; ranges checked in the entered unit; never silently rounded. Others unchanged: BP mmHg, pulse and RR per minute, SpO2 %, pain 0–10, weight kg.
10. **Staff wall board (new screen, offered to the trial team as a proposal):** a read-only TV at the nurses' station, readable from across the room: per zone, tokens with wait vs target, re-triage due, "Red not seen", "With". **No names, no complaints** (crowded EDs, relatives nearby; DPDP). Paired and locked like the waiting-room display; fed by a display-safe projection with no name fields. Built as a working screen so the team can try it; kept or dropped on their feedback.
11. **No retyping:** every board field comes from registration, triage or doctor actions. Never add a board field that someone must update by hand (Patterson et al. 2010: hand-updated e-boards were 12–13% inaccurate and little used).
12. **Death (clinical feedback F19):** a brought-dead arrival awaiting a doctor shows a black dashed-outline marker "✝ Brought dead · awaiting confirmation", pinned first; filled Black only after a doctor's death disposition (ADR 0015 B10 unchanged). Unresponsive (P/U on AVPU) stays Red, as the G.O. form says.

## Considered options
- A (calm, per-row zone column), B (NHS/GOV.UK plainness: clearest, but reads as a government form), C (graphite command centre: dashboard tiles the brief rules out, dark-heavy).
- **E, zone columns of cards:** the blind reviewer's favourite look, but it scrolls at 17 patients and real census is higher; the research says columns only when the whole census fits. Kept in the design gallery as the documented alternative.
- One layout only: rejected after a Kerala ED doctor (F20) asked for both; the cost is one extra board view (~1 PR) and its tests. A per-site toggle stays rejected (one reading habit on shared screens).

## Consequences
- D1 step 3 rebuilds the gallery mockups in D on spartan/ui + AG Grid (group headers are hand-built full-width rows: AG Grid row grouping is Enterprise-only) and adds the wall board; then U2–U4 rebuild the screens (U4 includes the E switch) and a new step U5 builds the wall board (API projection, pairing, screen).
- Tests: no zone colour on non-zone UI; every timer state has text; a mismatch arrival sorts first in its group; °F/°C round-trip; the wall board payload has no name or complaint fields.
- The temperature setting needs a site configuration value before S18 exists.
